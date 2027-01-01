using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Rectangle = System.Drawing.Rectangle;

namespace PokeCatchLauncher
{
    // Edge stays a normal top-level window. An owned, non-activating palette follows its bounds.
    public partial class GameDock : Window
    {
        [StructLayout(LayoutKind.Sequential)] struct Rect
        {
            public int Left, Top, Right, Bottom;
            public Rectangle Bounds => Rectangle.FromLTRB(Left,Top,Right,Bottom);
        }
        [StructLayout(LayoutKind.Sequential)] struct MonitorInfo
        {
            public int Size;
            public Rect Monitor, Work;
            public uint Flags;
        }
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int field,out Rect frame,int bytes);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect frame);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h,int index,int style);

        readonly DispatcherTimer timer = new DispatcherTimer();
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        readonly PlannerHost host;
        readonly Browser browser;
        readonly string id,folder,origin;
        readonly bool publicCard;
        readonly Action home;
        internal Action<string> OfferRepair { get; set; }
        readonly int pid;
        readonly ToolTip notice = new ToolTip {Placement=PlacementMode.Right, StaysOpen=true, IsHitTestVisible=false};
        readonly DispatcherTimer hideNotice = new DispatcherTimer {Interval=TimeSpan.FromSeconds(5)};
        internal readonly IntPtr Target;
        internal bool Ended { get; private set; }
        internal static bool PausedForUpdate { get; set; }
        internal bool HasTransfer => !Ended && (busy || opening ||
            (pending!=null && !host.Acknowledged(id,pending.Revision)));
        IntPtr own;
        bool compact,busy,checkingDownload,opening;
        static bool hasWindowDpi = true;
        DateTime started;
        DockExport.Result pending;
        DateTime published;
        bool delayed;

        internal GameDock(Row row, IntPtr target, PlannerHost host, Browser browser, Action home, string origin = Browser.Url)
        {
            this.host = host;
            this.browser = browser;
            this.folder = browser.GetDirectory(row.Account.Id);
            this.home = home;
            this.origin = origin;
            id = row.Account.Id;
            publicCard = row.Account.PublicCard;
            pid = row.Current.Pid;
            Target = target;
            InitializeComponent();
            DataContext = row;
            Title = "训练家助手 · " + row.Name;
            ToolTipService.SetShowOnDisabled(Sync,true);
            ToolTipService.SetShowOnDisabled(Small,true);
            State("待同步","选中游戏分页，同步收藏、养成进度和派遣等数据","同\n步","Sub");
            hideNotice.Tick += (s,e) => { notice.IsOpen=false; hideNotice.Stop(); };
            timer.Interval = TimeSpan.FromMilliseconds(40);
            timer.Tick += (s,e) => Follow();
            Closed += (s,e) =>
            {
                Ended=true;
                stop.Cancel();
                timer.Stop();
                hideNotice.Stop();
                notice.IsOpen=false;
            };
        }

        internal void Attach()
        {
            if (!Native.BelongsTo(Target,pid)) throw new InvalidOperationException("游戏窗口已关闭。");
            var interop = new WindowInteropHelper(this) {Owner=Target};
            own = interop.EnsureHandle();
            // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW. Keep the game tab selected even on press.
            SetWindowLong(own,-20,GetWindowLong(own,-20) | 0x08000080);
            HwndSource.FromHwnd(own).AddHook(Activation);
            timer.Start();
            Follow();
        }

        IntPtr Activation(IntPtr h,int message,IntPtr w,IntPtr l,ref bool handled)
        {
            if (message==0x21) { handled=true; return new IntPtr(3); } // WM_MOUSEACTIVATE / MA_NOACTIVATE
            return IntPtr.Zero;
        }

        uint TargetDpi()
        {
            if (hasWindowDpi)
            {
                try
                {
                    uint dpi = GetDpiForWindow(Target);
                    if (dpi > 0) return dpi;
                }
                catch (EntryPointNotFoundException) { hasWindowDpi=false; }
            }
            return (uint)Math.Round(VisualTreeHelper.GetDpi(this).PixelsPerInchX);
        }

        void PositionDock()
        {
            var screen = new MonitorInfo { Size=Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(MonitorFromWindow(Target,2),ref screen)) return;
            if (DwmGetWindowAttribute(Target,9,out var r,16)!=0 && !GetWindowRect(Target,out r)) return;
            var box = DockPlacement.Calculate(r.Bounds,screen.Work.Bounds,TargetDpi(),out bool small);
            if (box.IsEmpty)
            {
                if (IsVisible) Hide();
                notice.IsOpen=false;
                return;
            }
            if (compact!=small || !IsVisible)
            {
                compact=small;
                Rail.Visibility=compact ? Visibility.Collapsed : Visibility.Visible;
                Handle.Visibility=compact ? Visibility.Visible : Visibility.Collapsed;
                if (!IsVisible) Show();
            }
            // WPF can resize the owned HWND again on WM_DPICHANGED. Compare the
            // actual bounds instead of assuming the previous request still holds.
            if (!GetWindowRect(own,out var actual) || actual.Bounds!=box)
            {
                notice.IsOpen=false;
                SetWindowPos(own,IntPtr.Zero,box.X,box.Y,box.Width,box.Height,0x214);
            }
        }

        internal void Follow()
        {
            if (Ended) return;
            if (!Native.BelongsTo(Target,pid)) { Close(); return; }
            if (!IsWindowVisible(Target) || Native.IsIconic(Target))
            {
                if (IsVisible) Hide();
                notice.IsOpen=false;
                return;
            }
            PositionDock();
            if (busy && !checkingDownload && DateTime.UtcNow-started>TimeSpan.FromSeconds(5))
            {
                checkingDownload=true;
                State("等下载","请检查 Edge 下载提示。连续导出可能需要为当前游戏站点允许下载多个文件。","等\n待","Amber",true);
            }
            if (pending==null || busy) return;
            if (host.Acknowledged(id,pending.Revision))
            {
                var done = pending; pending=null;
                State("已同步\n"+DateTime.Now.ToString("HH:mm"),done.Retained ?
                    "导入成功，临时文件仍在下载目录。" : "数据已保存到本账号的助手页面。","完\n成","Mint",done.Retained);
            }
            else if (!delayed && DateTime.UtcNow-published>TimeSpan.FromSeconds(7))
            {
                delayed=true;
                State("待接收","已读取数据。点击侧栏的「助手页面」完成接收。","待\n收","Amber",true);
            }
        }

        void State(string text,string detail,string small,string color,bool show=false)
        {
            Status.Text=text;
            Status.Foreground=(Brush)FindResource(color);
            Small.Background=(Brush)FindResource(color=="Sub"?"Mint":color);
            SmallLabel.Text=small;
            Status.ToolTip=Small.ToolTip=Sync.ToolTip=detail;
            notice.IsOpen=false;
            hideNotice.Stop();
            if (show && IsVisible) Notice(compact ? Small : Sync,detail);
        }
        void Notice(Button anchor,string detail)
        {
            notice.IsOpen=false;
            hideNotice.Stop();
            notice.PlacementTarget=anchor;
            notice.Content=new TextBlock {Text=detail,MaxWidth=290, TextWrapping=TextWrapping.Wrap};
            notice.IsOpen=true;
            hideNotice.Start();
        }
        void SetActions(bool enabled)
        {
            Sync.IsEnabled=Small.IsEnabled=Planner.IsEnabled=SmallPlanner.IsEnabled=enabled;
        }
        async void Planner_Click(object sender,RoutedEventArgs e)
        {
            if (opening || busy || Ended) return;
            opening=true;
            SetActions(false);
            notice.IsOpen=false;
            try
            {
                await browser.ShowPlannerAsync(id,Target,pid,host.Url(id));
            }
            catch(Exception ex)
            {
                if (!Ended && IsVisible) Notice(compact ? SmallPlanner : Planner,ex.GetBaseException().Message);
            }
            finally { opening=false; if (!Ended) SetActions(true); }
        }
        void Home_Click(object sender,RoutedEventArgs e) => home();
        async void Sync_Click(object sender,RoutedEventArgs e) => await SyncNow();
        internal async Task SyncNow()
        {
            if (busy || opening || Ended) return;
            if (PausedForUpdate) { State("更新中","启动器更新后即可同步。","更\n新","Amber",true); return; }
            busy=true;
            checkingDownload=false;
            started=DateTime.UtcNow;
            pending=null;
            SetActions(false);
            State("读取中","正在核对游戏分页与导出文件","读\n取","Sub");
            try
            {
                var manual = new Progress<string>(message =>
                {
                    if (Ended || !busy) return;
                    checkingDownload=true;
                    State("点书签",message,"手\n动","Amber",true);
                    hideNotice.Interval=TimeSpan.FromSeconds(12);
                });
                var result = await Task.Run(()=>DockExport.Sync(host,folder,id,Target,pid,origin,stop.Token,publicCard,manual));
                if (Ended) return;
                pending=result;
                delayed=false;
                published=DateTime.UtcNow;
                State("导入中","已读取数据，等待助手页面保存","导\n入","Sub");
                Follow();
            }
            catch(DockExport.FavoriteIssue ex)
            {
                if (Ended) return;
                State("请重试",ex.Message + " 可从账号菜单「…」修复同步书签。","重\n试","Amber",OfferRepair == null);
                OfferRepair?.Invoke(ex.Message);
            }
            catch(Exception ex)
            {
                if (!Ended) State("请重试",ex.GetBaseException().Message,"重\n试","Amber",true);
            }
            finally { busy=false; hideNotice.Interval=TimeSpan.FromSeconds(5); if (!Ended) SetActions(true); }
        }
    }
}
