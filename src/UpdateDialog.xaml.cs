using System;
using System.Diagnostics;
using System.Windows;

namespace PokeCatchLauncher
{
    public partial class UpdateDialog : Window
    {
        private readonly LauncherUpdates updates;
        private bool closed;

        internal UpdateDialog(Window owner,LauncherUpdates updates,bool install=false)
        {
            InitializeComponent();
            Owner=owner;
            Repo.Text=updates.Repository??"";
            Repo.IsReadOnly=updates.Pinned;
            Auto.Content=$"启动时及每 {LauncherUpdates.CheckInterval.TotalMinutes:0} 分钟检查一次，发现新版时弹窗";
            Auto.IsChecked=updates.Automatic;
            if (updates.Pinned) RepoHint.Text="发布者已在此版本中指定更新仓库。";
            this.updates=updates;
            if(updates.Signed) RepoHint.Text="优先从 Cloudflare 检查和下载，失败后尝试 GitHub。更新包须通过签名校验。";
            Closing+=(s,e)=>{if(updates.Installing&&!updates.Restarting&&!Dispatcher.HasShutdownStarted)e.Cancel=true;};
            CurrentVersion.Text="当前版本  "+LauncherUpdates.Label(LauncherUpdates.Installed);
            SourceInitialized+=(s,e)=>MainWindow.DarkTitle(this);
            updates.Changed+=Render;
            Closed+=(s,e)=>{ closed=true; updates.Changed-=Render; };
            Loaded+=async(s,e)=>
            {
                if (updates.Repository==null) Repo.Focus();
                else if (install && updates.Available) await updates.InstallAsync();
                else if (!updates.Available) await updates.CheckAsync(true,()=>!closed);
            };
            Render();
        }

        internal bool Dirty => Repo.Text.Trim()!=(updates.Repository??"") || Auto.IsChecked!=updates.Automatic;
        private void Edited(object sender,RoutedEventArgs e)
        {
            if (updates!=null) Render();
        }
        private void ShowProblem(string text)
        {
            Problem.Text=text;
            Problem.Visibility=string.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;
        }
        private void Render()
        {
            bool empty=string.IsNullOrWhiteSpace(Repo.Text);
            Repo.IsEnabled=Auto.IsEnabled=!updates.Checking;
            Check.IsEnabled=!updates.Checking && (!empty || Dirty);
            Check.Content=updates.Checking?"检查中…":Dirty?(empty?"保存设置":"保存并检查"):"检查更新";
            Visit.Visibility=!Dirty && updates.Available ? Visibility.Visible : Visibility.Collapsed;
            Visit.ToolTip=GitHubReleases.ReleaseUrl(updates.Repository);
            if(updates.Signed)
            {
                bool busy=updates.Checking||updates.Installing;
                CurrentVersion.Text="当前 "+LauncherUpdates.Label(LauncherUpdates.Installed)+"  ·  同步组件 r"+updates.LocalRevision;
                Check.IsEnabled=Auto.IsEnabled=!busy;
                Visit.Visibility=!Dirty && updates.Available ? Visibility.Visible : Visibility.Collapsed;
                Visit.Content=updates.ActionLabel;
                Visit.ToolTip="下载并验证更新包";
                Visit.IsEnabled=!busy;
                Headline.Text=updates.Installing?"正在更新":updates.Checking?"正在检查更新…":updates.Available?updates.UpdateLabel:
                    updates.Error!=null?"检查未完成":updates.Progress!=null?"更新完成":"启动器更新";
                Detail.Text=updates.Progress??(updates.Available?
                  updates.Description+"\n"+(updates.ApplicationAvailable?"更新完成后自动重启启动器。游戏窗口会保留。":"关闭对应账号的专用 Edge 后，下次启动游戏时应用新书签。"):
                  updates.Latest!=null && updates.Error==null?"启动器和同步组件均为最新版本。":"发现新版会提醒你，确认后再下载。");
                ShowProblem(Dirty?null:updates.Error);
                return;
            }
            ShowProblem(Dirty?null:updates.Error);
            Headline.Text="启动器更新";
            Detail.Text="只检查 GitHub 正式版。你可以自行决定何时下载和更换启动器。";
            if (empty || Dirty)
            {
                Headline.Text=empty?"设置更新来源":"保存更新设置";
                Detail.Text=empty?"仓库地址留空时不会连接 GitHub。建好公开仓库后，填入地址即可启用更新提醒。"
                    :"请确认这是启动器的发布仓库。保存后将立即检查一次最新正式版。";
            }
            else if (updates.Checking) Headline.Text="正在检查 GitHub…";
            else if (updates.Error!=null) Headline.Text="本次检查未完成";
            else if (updates.Available)
            {
                Headline.Text="发现新版 "+LauncherUpdates.Label(updates.Latest);
                Detail.Text="前往 GitHub 查看更新说明并下载新版。等同步完成后，从托盘退出旧启动器，再运行新版。";
            }
            else if (updates.Latest!=null)
            {
                Headline.Text="没有更新的版本";
                Detail.Text="GitHub 最新正式版为 "+LauncherUpdates.Label(updates.Latest)+"。";
            }
        }
        private async void Check_Click(object sender,RoutedEventArgs e)
        {
            try
            {
                if (Dirty)
                {
                    updates.Configure(Repo.Text,Auto.IsChecked==true);
                    Repo.Text=updates.Repository??"";
                }
                await updates.CheckAsync(true,()=>!closed);
            }
            catch (InvalidOperationException ex) { ShowProblem(ex.Message); }
        }
        private async void Visit_Click(object sender,RoutedEventArgs e)
        {
            if(updates.Signed && !Dirty){ await updates.InstallAsync(); return; }
            var link=GitHubReleases.ReleaseUrl(updates.Repository);
            if (Dirty || link==null || !updates.Available) return;
            try { using (Process.Start(new ProcessStartInfo(link) {UseShellExecute=true})) { } }
            catch (Exception) { ShowProblem("无法打开浏览器，请手动访问 "+link); }
        }
    }
}
