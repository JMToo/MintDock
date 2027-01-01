using System;
using System.Windows;
using System.Windows.Media;

namespace PokeCatchLauncher
{
    public partial class BookmarkRepairDialog : Window
    {
        private readonly Func<bool> repair;
        internal BookmarkRepairDialog(Window owner,string name,string message,Func<bool> repair)
        {
            InitializeComponent();
            if (owner != null) Owner = owner;
            Account.Text = "账号 · " + name;
            Reason.Text = message;
            this.repair = repair;
            SourceInitialized += (s,e) => MainWindow.DarkTitle(this);
        }
        private void Repair_Click(object sender,RoutedEventArgs e)
        {
            if (!Repair.IsEnabled) return;
            Repair.IsEnabled = false;
            try
            {
                if (!repair()) return;
                Header.Text = "同步书签已就位";
                Steps.Visibility = Repair.Visibility = Visibility.Collapsed;
                Result.Foreground = (Brush)FindResource("Text");
                Result.Text = "已确认 PC Box 在收藏栏首位。请从启动器重新打开游戏，等读档完成后点击「同步数据」。";
                Dismiss.Content = "知道了";
                Dismiss.Focus();
            }
            catch(Exception ex) { Result.Text = ex.GetBaseException().Message; }
            finally
            {
                Result.Visibility = Visibility.Visible;
                Repair.IsEnabled = Repair.Visibility == Visibility.Visible;
            }
        }
    }
}
