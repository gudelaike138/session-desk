using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SessionDesk {
    sealed partial class Desk {
        Button Small(string name,bool strong=false){
            return new Button{Content=name,Style=(Style)Window.FindResource(typeof(Button)),Foreground=B(strong?"#FFFFFF":"#3556A7"),
                Padding=new Thickness(13,7,13,7),Background=B(strong?"#345AD6":"#EFF3FF"),FontWeight=FontWeights.SemiBold};
        }
        TextBlock Words(string value,double size=13,string color="#596A83"){
            var t=Text(value,size,color);t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;t.LineHeight=Math.Ceiling(size*1.6);
            return t;
        }
        Window Modal(string title,double width,double height) {
            var area=SystemParameters.WorkArea;
            return new Window{Title=title,Owner=Window,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Width=Math.Min(width,area.Width*.96),Height=Math.Min(height,area.Height*.96),MinWidth=Math.Min(415,area.Width*.90),
                MinHeight=Math.Min(295,area.Height*.75),FontSize=13,FontFamily=Window.FontFamily,Background=B("#FFFFFF"),
                Foreground=B("#162B49"),UseLayoutRounding=true,Icon=Window.Icon};
        }
        static bool ValidProject(string dir){
            try{return !string.IsNullOrWhiteSpace(dir)&&dir.Length>=3&&dir[1]==':'&&dir[2]=='\\'&&Directory.Exists(dir);}
            catch{return false;}
        }
        void NewTask(){
            if(!laidOut||!engine.Connected){Toast("请等待本机 Codex 引擎连接");Refresh();return;}
            if(newDraft==null){
                string dir=current!=null&&ValidProject(current.Cwd)?current.Cwd:prefs.LastProject;
                if(!ValidProject(dir))dir="";
                newDraft=new Session{
                    Provider=Source.Codex,Id="draft-"+Guid.NewGuid().ToString("N"),Name="新建 Codex 任务",
                    Owned=true,IsNew=true,Status=Stage.Waiting,Updated=U.Now,Cwd=dir,Sandbox="read-only",
                    Reason="选择项目目录并输入任务要求"
                };
            }
            chosen=source=0;search.Clear();focusKey=newDraft.Key;Render();
            if(ValidProject(newDraft.Cwd))input.Focus();
        }
        void DiscardNew(){
            if(newDraft==null||dispatching.Contains(newDraft.Key))return;
            if(HasDraft(newDraft.Key)&&!Confirm("取消新建","丢弃这条新任务的草稿和附件引用吗？原文件不会被删除。"))return;
            prefs.Aliases.Remove(newDraft.Key);ClearDraft(newDraft.Key);newDraft=null;Render();
        }
        void RenderNew(Session s){
            Txt("Heading").Text=s.Display;Txt("Heading").ToolTip="首次发送时创建会话";
            Txt("Origin").Text="会话台管理";Txt("Origin").Foreground=B("#355AD7");
            Txt("Meta").Text="   ·   可即时引导和排队";Txt("Meta").ToolTip=null;
            Txt("JumpLabel").Text="取消新建";Btn("Jump").ToolTip="关闭这条新任务草稿";
            V("ProgressToggle",false);
            F<Border>("Notice").Background=B("#F0F5FF");
            Txt("Situation").Foreground=F<System.Windows.Shapes.Ellipse>("NoticeDot").Fill=B("#3454A0");
            string warn=engine.SandboxNotice;
            Txt("Situation").Text=warn==""?"发送第一条消息后才会创建会话和使用模型额度":warn;
            if(warn!=""){
                F<Border>("Notice").Background=B("#FFF5E4");
                Txt("Situation").Foreground=F<System.Windows.Shapes.Ellipse>("NoticeDot").Fill=B("#A36517");
            }
            Txt("Situation").ToolTip=null;
            DraftState();
            if(loadedSig=="new:"+s.Id)return;
            loadedSig="new:"+s.Id;
            conversation.Children.Clear();viewer.ScrollToHome();following=false;
            var panel=new StackPanel{Margin=new Thickness(2,2,2,5)};
            panel.Children.Add(Text("工作目录",15,"#233958",true));
            var help=Words("Codex 会在所选文件夹中工作。请先核对目录，再开始任务。",12.5);
            help.Margin=new Thickness(0,6,0,10);panel.Children.Add(help);
            var row=new DockPanel();
            var browse=Small("选择文件夹");browse.Margin=new Thickness(8,0,0,0);DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);
            var folder=new TextBox{Text=s.Cwd??"",Padding=new Thickness(0),VerticalContentAlignment=VerticalAlignment.Center};
            var frame=new Border{CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1),BorderBrush=B("#C6D4EA"),Padding=new Thickness(11,8,11,8),Child=folder};
            row.Children.Add(frame);panel.Children.Add(row);
            var dirNote=Words(ValidProject(s.Cwd)?"":"请指定本机已存在的目录。",12,"#B36322");
            dirNote.Margin=new Thickness(0,4,0,3);panel.Children.Add(dirNote);
            folder.TextChanged+=delegate{
                if(current==null||current.Key!=s.Key||dispatching.Contains(s.Key))return;
                string path=folder.Text.Trim().Trim('"');
                if(path!=s.Cwd)Extras(s.Key).RemoveAll(z=>z.Kind=="skill");
                s.Cwd=path;dirNote.Text=ValidProject(path)?"":"请指定本机已存在的目录。";
                frame.BorderBrush=B(ValidProject(path)?"#B3C6F0":"#E9B981");
                RedrawChips();DraftState();
            };
            browse.Click+=delegate{
                using(var dlg=new System.Windows.Forms.FolderBrowserDialog()){
                    dlg.Description="请选择 Codex 工作目录";dlg.ShowNewFolderButton=true;
                    if(ValidProject(folder.Text))dlg.SelectedPath=folder.Text;
                    if(dlg.ShowDialog(new FolderOwner(Window))==System.Windows.Forms.DialogResult.OK)folder.Text=dlg.SelectedPath;
                }
            };
            var recent=new WrapPanel{Margin=new Thickness(0,1,0,6)};
            foreach(string db in latest.Items.Select(t=>t.Cwd).Concat(new[]{prefs.LastProject}).Where(ValidProject).Distinct(StringComparer.OrdinalIgnoreCase).Take(4)){
                string project=db;
                var b=Small(U.Cut(U.FolderName(project),22));b.ToolTip=project;b.FontSize=12;b.FontWeight=FontWeights.Normal;
                b.Padding=new Thickness(9,4,9,4);b.Margin=new Thickness(0,0,6,4);
                b.Click+=delegate{folder.Text=project;};recent.Children.Add(b);
            }
            panel.Children.Add(recent);
            var access=Text("操作权限",15,"#233958",true);access.Margin=new Thickness(0,9,0,10);panel.Children.Add(access);
            var modes=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};
            var ro=new RadioButton{Content="只读",IsChecked=s.Sandbox=="read-only",VerticalContentAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold};
            var rw=new RadioButton{Content="项目内编辑",IsChecked=s.Sandbox=="workspace-write",VerticalContentAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold};
            ro.GroupName=rw.GroupName="access";
            var left=ModeCard(ro,"适合提问、分析和检查项目。",new Thickness(0,0,5,0));
            var right=ModeCard(rw,"允许在项目目录内修改文件。",new Thickness(5,0,0,0));
            Action refresh=delegate{
                bool write=rw.IsChecked==true;
                left.Background=B(write?"#FAFBFD":"#F0F5FF");right.Background=B(write?"#F0F5FF":"#FAFBFD");
                left.BorderBrush=B(write?"#DFE6F4":"#8BA6F3");right.BorderBrush=B(write?"#8BA6F3":"#DFE6F4");
                s.Sandbox=write?"workspace-write":"read-only";DraftState();
            };
            ro.Checked+=delegate{refresh();};rw.Checked+=delegate{refresh();};
            modes.Children.Add(left);modes.Children.Add(right);panel.Children.Add(modes);
            refresh();
            var hint=Words("使用当前 Codex 登录和默认模型。插件操作仍受各自授权限制。",12);
            hint.Margin=new Thickness(0,12,0,0);panel.Children.Add(hint);
            conversation.Children.Add(panel);
        }
        sealed class FolderOwner:System.Windows.Forms.IWin32Window {
            public IntPtr Handle{get;private set;}
            public FolderOwner(Window w){Handle=new System.Windows.Interop.WindowInteropHelper(w).Handle;}
        }
        Border ModeCard(RadioButton radio,string note,Thickness margin){
            var panel=new StackPanel();
            panel.Children.Add(radio);
            var details=Words(note,12);details.Margin=new Thickness(18,4,0,0);panel.Children.Add(details);
            var b=new Border{Margin=margin,Padding=new Thickness(13,12,12,11),CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(1),Child=panel,Cursor=Cursors.Hand};
            b.MouseLeftButtonDown+=delegate{radio.IsChecked=true;};
            return b;
        }
        bool CanPick(){return current!=null&&current.Provider==Source.Codex&&!dispatching.Contains(current.Key)&&!picking&&!current.Parked;}
        void Attach(){
            if(!CanPick())return;
            var target=current;
            var dialog=new OpenFileDialog{Title="添加图片或本地文件引用",Multiselect=true,CheckFileExists=true,Filter="所有文件|*.*|本地图片|*.png;*.jpg;*.jpeg;*.webp"};
            if(ValidProject(target.Cwd))dialog.InitialDirectory=target.Cwd;
            if(dialog.ShowDialog(Window)==true&&current!=null&&current.Key==target.Key)AddFiles(dialog.FileNames);
        }
        void AddFiles(string[] paths){
            if(!CanPick()||paths==null)return;
            var s=current;var list=Extras(s.Key);int skipped=0;
            foreach(var path in paths){
                try {
                    if(list.Count>=12||path.StartsWith(@"\\")||!File.Exists(path)){skipped++;continue;}
                    var f=new FileInfo(path);
                    bool image=new[]{".png",".jpg",".jpeg",".webp"}.Contains(f.Extension.ToLowerInvariant());
                    if(image&&(f.Length==0||f.Length>15*1024*1024)){skipped++;continue;}
                    if(!list.Any(x=>string.Equals(x.Path,path,StringComparison.OrdinalIgnoreCase)))
                        list.Add(new Choice(image?"localImage":"file",f.Name,path));
                }catch{skipped++;}
            }
            if(skipped>0)Toast("已跳过 "+skipped+" 项。仅支持本地文件，图片不超过 15 MB，最多选择 12 项。");
            parked[s.Key]=s;RedrawChips();DraftState();input.Focus();
        }
        async void Pick(string kind){
            if(!CanPick())return;
            bool skill=kind=="skill";var s=current;
            if(skill&&!ValidProject(s.Cwd)){Toast("请先选择本地工作目录");return;}
            string dir=s.Cwd;picking=true;DraftState();
            try {
                var available=await Task.Run(()=>engine.Tools(kind,dir,s.Id));
                if(current==null||current.Key!=s.Key||closing)return;
                if(skill&&current.Cwd!=dir){Toast("工作目录已更改，请重新选择技能");return;}
                if(available.Count==0){Toast(skill?"此目录中没有可用技能":"未找到可调用的应用，请在 Codex 中检查插件授权");return;}
                var list=Extras(s.Key);
                var chosenIds=new HashSet<string>(list.Where(t=>t.Kind==kind).Select(t=>t.Identity));
                var dialog=Modal(skill?"选择技能":"选择插件",550,590);
                var box=new DockPanel{Margin=new Thickness(19,16,19,16)};
                dialog.Content=box;
                var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);box.Children.Add(top);
                top.Children.Add(Text(skill?"可用技能  ·  "+available.Count:"已连接的应用  ·  "+available.Count,17,"#193250",true));
                var summary=Words(skill?"根据当前目录读取。选中后会把技能和本次消息一起发送。":"仅显示 Codex 当前标记为可调用的应用。具体操作仍需相应权限。",12.5);
                summary.Margin=new Thickness(0,5,0,12);top.Children.Add(summary);
                var filter=new TextBox{FontSize=14,Padding=new Thickness(7,7,7,7),BorderBrush=B("#CAD6EB")};
                System.Windows.Automation.AutomationProperties.SetName(filter,skill?"搜索技能":"搜索插件");
                var finder=new Grid{Margin=new Thickness(0,0,0,8)};finder.Children.Add(filter);
                var hint=Text(skill?"搜索技能名称或说明":"搜索插件名称",13,"#7C8DA8");hint.Margin=new Thickness(10,0,0,0);hint.IsHitTestVisible=false;finder.Children.Add(hint);top.Children.Add(finder);
                var footer=new DockPanel{Margin=new Thickness(0,13,0,0)};
                DockPanel.SetDock(footer,Dock.Bottom);box.Children.Add(footer);
                var apply=Small("添加到消息",true);DockPanel.SetDock(apply,Dock.Right);footer.Children.Add(apply);
                var cancel=Small("取消");cancel.IsCancel=true;cancel.Margin=new Thickness(0,0,9,0);DockPanel.SetDock(cancel,Dock.Right);footer.Children.Add(cancel);
                var count=Text("",12.5,"#5C6F8D");footer.Children.Add(count);
                var stack=new StackPanel();
                var view=new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
                box.Children.Add(view);
                Action update=delegate{
                    int n=chosenIds.Count+list.Count(x=>x.Kind!=kind);
                    apply.IsEnabled=n<=12;
                    count.Text=n>12?"最多选择 12 项":"已选 "+chosenIds.Count+" 项";
                    apply.Content=chosenIds.Count==0?"确认":"添加到消息";
                };
                Action draw=delegate{
                    stack.Children.Clear();hint.Visibility=filter.Text==""?Visibility.Visible:Visibility.Collapsed;
                    foreach(var x in available.Where(x=>(x.Name+" "+x.Info).IndexOf(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0)){
                        var item=x;
                        var card=new StackPanel{Margin=new Thickness(6,0,0,0)};
                        card.Children.Add(Text(item.Name,13.5,"#203554",true));
                        if(skill){
                            var desc=Words(item.Info,12);desc.MaxHeight=40;desc.TextTrimming=TextTrimming.CharacterEllipsis;desc.Margin=new Thickness(0,2,0,0);card.Children.Add(desc);
                        }
                        var check=new CheckBox{Content=card,IsChecked=chosenIds.Contains(item.Identity),VerticalContentAlignment=VerticalAlignment.Center,
                            HorizontalContentAlignment=HorizontalAlignment.Stretch,Cursor=Cursors.Hand,ToolTip=skill?item.Info+"\n"+item.Path:item.Info};
                        var wrap=new Border{Child=check,Background=B(check.IsChecked==true?"#EEF4FF":"#F8FAFD"),CornerRadius=new CornerRadius(8),
                            Padding=new Thickness(12,9,10,9),Margin=new Thickness(0,1,5,4)};
                        check.Checked+=delegate{chosenIds.Add(item.Identity);wrap.Background=B("#EEF4FF");update();};
                        check.Unchecked+=delegate{chosenIds.Remove(item.Identity);wrap.Background=B("#F8FAFD");update();};
                        stack.Children.Add(wrap);
                    }
                    if(stack.Children.Count==0)stack.Children.Add(Words("没有匹配的项目。"));view.ScrollToHome();update();
                };
                filter.TextChanged+=delegate{draw();};dialog.Loaded+=delegate{filter.Focus();};
                apply.Click+=delegate{dialog.DialogResult=true;};draw();
                if(dialog.ShowDialog()!=true)return;
                if(current==null||s.Key!=current.Key){Toast("所选会话已发生变化，没有修改其他草稿");return;}
                list.RemoveAll(x=>x.Kind==kind);
                list.AddRange(available.Where(x=>chosenIds.Contains(x.Identity)));
                parked[s.Key]=s;RedrawChips();input.Focus();
            }catch(Exception e){Toast(Friendly(e));}
            finally{picking=false;DraftState();}
        }
    }
}
