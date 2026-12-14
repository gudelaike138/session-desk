using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
namespace SessionDesk {
    sealed partial class Desk {
        const string tip="Codex 使用本机官方 App Server。排队消息交给原会话，可能需在原应用确认；只有会话台管理的任务可即时引导。运行中 * 表示根据桌面端近期活动推断，可能稍有延迟。\n\n新任务默认只读，可在开始前选择项目内编辑。会话台不自动批准执行命令或修改文件。图片会作为模型输入，普通文件仅发送本地路径。\n\n反重力沿用本机只读索引，命令行回复使用 agy 沙箱。草稿仅留在本窗口。每 2.5 秒刷新。";
        static string TimeLabel(int m){return m==0?"不显示":m>=60?(m/60)+" 小时":m+" 分钟";}
        static ContextMenu Menu(FrameworkElement anchor){
            return new ContextMenu{PlacementTarget=anchor,Placement=PlacementMode.Bottom,
                FontFamily=new System.Windows.Media.FontFamily("Microsoft YaHei UI"),MinWidth=206,FontSize=13,Background=System.Windows.Media.Brushes.White,Padding=new Thickness(4)};
        }
        static MenuItem ActionItem(ItemsControl menu,string label,Action call,bool? on=null){
            var item=new MenuItem{Header=label,Padding=new Thickness(8,6,12,6),Cursor=Cursors.Hand,Foreground=B("#253756")};
            if(on.HasValue){item.IsCheckable=true;item.IsChecked=on.Value;}
            item.Click+=delegate{call();};menu.Items.Add(item);return item;
        }
        void Rescan(){revision++;Save();Refresh();}
        void SetMinutes(int minutes){prefs.Minutes=minutes;Rescan();}
        void KeepMenu(Button anchor) {
            var menu=Menu(anchor);
            menu.Items.Add(new MenuItem{Header="完成后显示多久",IsEnabled=false,FontWeight=FontWeights.SemiBold});
            foreach(int m in new[]{0,5,15,30,60,180,1440}){
                int min=m;ActionItem(menu,TimeLabel(m),()=>SetMinutes(min),prefs.Minutes==m);
            }
            menu.IsOpen=true;
        }
        void Options(Button anchor) {
            var menu=Menu(anchor);
            var choice=new MenuItem{Header="会话来源",Padding=new Thickness(8,6,12,6)};
            menu.Items.Add(choice);
            for(int i=0;i<3;i++){
                int index=i;ActionItem(choice,new[]{"全部来源","Codex","反重力"}[i],()=>{source=index;Render();},source==i).IsEnabled=i!=2||prefs.Antigravity;
            }
            ActionItem(menu,"接入反重力",delegate{prefs.Antigravity=!prefs.Antigravity;source=0;Rescan();},prefs.Antigravity);
            ActionItem(menu,"包含命令行会话",delegate{prefs.IncludeCLI=!prefs.IncludeCLI;Rescan();},prefs.IncludeCLI);
            ActionItem(menu,"显示反重力临时协作",delegate{prefs.ShowHelpers=!prefs.ShowHelpers;Rescan();},prefs.ShowHelpers).IsEnabled=prefs.Antigravity&&prefs.IncludeCLI;
            menu.Items.Add(new Separator());
            ActionItem(menu,"需要处理时播放提示音",delegate{prefs.Beep=!prefs.Beep;Save();},prefs.Beep);
            ActionItem(menu,"恢复手动隐藏的会话",delegate{prefs.Hidden.Clear();Rescan();},null).IsEnabled=prefs.Hidden.Count>0;
            ActionItem(menu,"会话读取说明",delegate{MessageBox.Show(Window,tip,"会话台 · 本地模式",MessageBoxButton.OK,MessageBoxImage.Information);});
            menu.IsOpen=true;
        }
        void Rename(Session s){
            string saved;prefs.Aliases.TryGetValue(s.Key,out saved);
            var w=new Window{Owner=Window,Title="设置本地短标题",WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Width=445,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,Background=B("#FAFBFE"),
                FontFamily=Window.FontFamily,FontSize=13,ShowInTaskbar=false};
            var content=new StackPanel{Margin=new Thickness(20)};
            var note=Text("只影响会话台，留空可恢复原名。",13,"#4B5C74");content.Children.Add(note);
            var title=Text(U.Cut(s.Name,60),12,"#71829C");title.Margin=new Thickness(0,7,0,0);
            content.Children.Add(title);
            var editor=new TextBox{Text=saved??"",MaxLength=40,FontSize=15,Padding=new Thickness(8),MinHeight=40,
                VerticalContentAlignment=VerticalAlignment.Center,Background=B("#FFFFFF"),BorderBrush=B("#89A6F1")};
            content.Children.Add(new Border{Margin=new Thickness(0,14,0,17),Child=editor,BorderBrush=B("#B2C6F2"),
                BorderThickness=new Thickness(1),Background=B("#FFFFFF"),CornerRadius=new CornerRadius(5)});
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            var cancel=new Button{Content="取消",IsCancel=true,MinWidth=78,Margin=new Thickness(0,0,9,0)};
            var ok=new Button{Content="保存",IsDefault=true,MinWidth=78,Foreground=B("#FFFFFF"),Background=B("#355AD7")};
            cancel.Style=ok.Style=(Style)Window.FindResource(typeof(Button));
            ok.Click+=delegate{w.DialogResult=true;};
            buttons.Children.Add(cancel);buttons.Children.Add(ok);content.Children.Add(buttons);w.Content=content;
            w.Loaded+=delegate{editor.Focus();editor.SelectAll();};
            if(w.ShowDialog()!=true)return;
            if(string.IsNullOrWhiteSpace(editor.Text))prefs.Aliases.Remove(s.Key);
            else prefs.Aliases[s.Key]=editor.Text.Trim();
            Save();Render();Toast("已更新本地短标题");
        }
        void More(FrameworkElement anchor,Session s){
            var menu=Menu(anchor);
            ActionItem(menu,"设置本地短标题     F2",delegate{Rename(s);});
            if(s.IsNew){
                ActionItem(menu,"取消新建",delegate{DiscardNew();});menu.IsOpen=true;return;
            }
            if(s.Provider==Source.Codex&&!s.Owned){
                var take=ActionItem(menu,"在会话台接续（只读）",delegate{Adopt(s);});
                take.IsEnabled=!s.IsActive&&!s.Uncertain&&!s.Busy&&!s.Parked&&s.Queued==0&&!dispatching.Contains(s.Key);
                take.ToolTip="仅适用于未被桌面端占用的空闲任务，接续后支持即时引导";
            }
            var msg=loadedSig==s.Signature?messages.LastOrDefault(m=>!m.User):null;
            ActionItem(menu,"复制最新回复",delegate{if(msg!=null&&Copy(msg.Text))Toast("已复制最新回复");}).IsEnabled=msg!=null;
            ActionItem(menu,"复制会话编号",delegate{if(Copy(s.Id))Toast("已复制会话编号");});
            ActionItem(menu,"复制项目路径",delegate{if(Copy(s.Cwd))Toast("已复制项目路径");}).IsEnabled=!string.IsNullOrWhiteSpace(s.Cwd);
            ActionItem(menu,"会话详情",delegate{
                MessageBox.Show(Window,s.Name+"\n\n"+s.Label+"  ·  "+s.StatusText+"\n"+s.Id+"\n"+s.Cwd+"\n\n"+(s.Reason==""?s.Summary:s.Reason),"会话详情",MessageBoxButton.OK,MessageBoxImage.Information);
            });
            menu.Items.Add(new Separator());
            if(failures.ContainsKey(s.Key))ActionItem(menu,"清除发送提醒",delegate{failures.Remove(s.Key);Render();});
            if(HasDraft(s.Key))ActionItem(menu,"清空当前草稿",delegate{if(current!=null&&s.Key==current.Key)ClearDraft(s.Key);}).IsEnabled=!dispatching.Contains(s.Key);
            var hide=ActionItem(menu,"隐藏至下次更新",delegate{
                prefs.Hidden[s.Key]=s.Updated;Rescan();Toast("已从列表隐藏，不影响原对话");
            });
            hide.IsEnabled=!sending.ContainsKey(s.Key)&&!HasDraft(s.Key)&&!dispatching.Contains(s.Key)&&s.Queued==0&&!s.Pending&&!(s.Owned&&s.IsActive);
            menu.IsOpen=true;
        }
    }
}
