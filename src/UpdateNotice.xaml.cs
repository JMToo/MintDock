using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace PokeCatchLauncher
{
    // Independent of the launcher window, which may be hidden in the tray.
    public partial class UpdateNotice : Window
    {
        private readonly string link;
        private Action install;
        internal void SetUpdate(LauncherUpdates updates,Action start)
        {
            Headline.Text=updates.UpdateLabel;
            Current.Text="当前 "+LauncherUpdates.Label(LauncherUpdates.Installed)+"  ·  同步组件 r"+updates.LocalRevision;
            Description.Text=updates.Description+"\n\n"+(updates.ApplicationAvailable?
                "更新后会重启启动器，保留游戏窗口。":"已打开的账号保存游戏并重新打开专用 Edge 后生效。");
            Visit.Content=updates.ActionLabel;
            Visit.ToolTip="校验发布签名后应用更新";
            Dismiss.Content="稍后更新";
            install=start;
        }
        private readonly DispatcherTimer highlight = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

        internal UpdateNotice(string repository, string version)
        {
            link = GitHubReleases.ReleaseUrl(repository) ?? throw new ArgumentException(nameof(repository));
            InitializeComponent();
            Headline.Text = "发现新版 " + version;
            Current.Text = "当前版本  " + LauncherUpdates.Label(LauncherUpdates.Installed) + "   ·   " + repository;
            Visit.ToolTip = link;
            SourceInitialized += (s,e) => MainWindow.DarkTitle(this);
            // Briefly float above the game without taking focus. Keep the window in the taskbar.
            Topmost = true;
            Loaded += (s,e) => highlight.Start();
            highlight.Tick += (s,e) => { highlight.Stop(); Topmost = false; };
            Closed += (s,e) => highlight.Stop();
            PreviewKeyDown += (s,e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        }

        private void Dismiss_Click(object sender, RoutedEventArgs e) => Close();

        private void Visit_Click(object sender, RoutedEventArgs e)
        {
            if(install!=null){ Close(); install(); return; }
            try { using (Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })) { } }
            catch (Exception)
            {
                Problem.Text = "无法打开浏览器，请手动访问 " + link;
                Problem.Visibility = Visibility.Visible;
                return;
            }
            Close();
        }
    }
}
