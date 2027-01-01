using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace PokeCatchLauncher
{
    public partial class MainWindow : Window
    {
        private readonly AccountStore store;
        private readonly Browser browser;
        private readonly PlannerHost planner;
        private readonly Dictionary<string,GameDock> docks = new Dictionary<string,GameDock>();
        private readonly ObservableCollection<Row> rows = new ObservableCollection<Row>();
        private readonly DispatcherTimer timer = new DispatcherTimer();
        private readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        private readonly LauncherUpdates updates;
        private readonly Forms.ToolStripMenuItem updateMenu = new Forms.ToolStripMenuItem();
        private readonly DispatcherTimer releaseTimer = new DispatcherTimer { Interval=LauncherUpdates.CheckInterval };
        private UpdateDialog updateDialog;
        private UpdateNotice updateNotice;
        private readonly System.Drawing.Icon trayIcon;
        private Session diagnostics;
        private DateTime testStarting;
        private bool refreshing, pendingRefresh, bulk, awake, closed, notified, exiting;
        private WindowState restoreState = WindowState.Normal;
        private string error;

        internal MainWindow(AccountStore store)
        {
            this.store = store;
            browser = new Browser(store);
            planner = new PlannerHost(store.Root);
            foreach (var a in store.Active) if (a.PublicCard) planner.AllowCard(a.Id, true);
            updates = new LauncherUpdates(store.Root);
            updates.BeforeInstall=PauseTransfers;
            updates.Resume+=()=>GameDock.PausedForUpdate=false;
            updates.InstalledApp+=ExitFromTray;
            InitializeComponent();
            SizeChanged += (s, e) => FitBanner();
            foreach (var a in store.Active) rows.Add(new Row(a) { Unavailable = true });
            Rows.ItemsSource = rows;
            SourceInitialized += (s, e) => DarkTitle(this);
            trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location);
            tray.Icon = trayIcon;
            tray.Text = "MintDock " + LauncherUpdates.Label(LauncherUpdates.Installed);
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("显示启动器", null, (s, e) => ShowLauncher());
            updateMenu.Click += (s,e) => OpenUpdates();
            menu.Items.Add(updateMenu);
            menu.Items.Add("退出", null, (s, e) => ExitFromTray()).ToolTipText = "退出启动器，保留游戏窗口";
            tray.ContextMenuStrip = menu;
            tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) ShowLauncher(); };
            tray.Visible = true;
            updates.Changed += RenderUpdates;
            updates.Notify += ShowUpdateNotice;
            RenderUpdates();
            releaseTimer.Tick += async (s,e) => await updates.CheckAsync(false);
            ContentRendered += StartReleaseChecks;
            timer.Interval = TimeSpan.FromSeconds(3);
            timer.Tick += async (s, e) => await UpdateAsync();
            StateChanged += (s, e) =>
            {
                if (WindowState == WindowState.Minimized) ToTray();
                else restoreState = WindowState;
            };
            Closing += (s, e) =>
            {
                if (exiting || Dispatcher.HasShutdownStarted) return;
                e.Cancel = true;
                Dispatcher.BeginInvoke(new Action(ToTray));
            };
            Application.Current.SessionEnding += SessionEnding;
            Loaded += async (s, e) => { timer.Start(); await UpdateAsync(); };
            Closed += OnClosed;
            RenderSummary();
        }

        private void StartReleaseChecks(object sender,EventArgs e)
        {
            ContentRendered -= StartReleaseChecks;
            releaseTimer.Start();
            _ = updates.CheckAsync(false);
        }

        private void RenderUpdates()
        {
            if (!updates.Available) updateNotice?.Close();
            string version=LauncherUpdates.Label(LauncherUpdates.Installed);
            string next=updates.Installing ? "正在更新…" : updates.Available ? updates.UpdateLabel : null;
            UpdateLabel.Text=next ?? version + (updates.Checking ? "  ·  检查中" : "  ·  检查更新");
            VersionButton.Foreground=(Brush)FindResource(updates.Available?"Mint":"Text");
            updateMenu.Text=next ?? "检查更新";
        }

        private void ShowUpdateNotice(string version)
        {
            if (closed || exiting || Dispatcher.HasShutdownStarted) return;
            // An open settings dialog will display the result of the same request.
            if (updateDialog != null && !updateDialog.Dirty) return;
            updateNotice?.Close();
            var notice = new UpdateNotice(updates.Repository, version);
            if(updates.Signed) notice.SetUpdate(updates,()=>OpenUpdates(true));
            notice.Closed += (s,e) => { if (updateNotice == notice) updateNotice = null; };
            updateNotice = notice;
            notice.Show();
        }

        private void Updates_Click(object sender,RoutedEventArgs e) => OpenUpdates();
        private async Task PauseTransfers()
        {
            GameDock.PausedForUpdate=true;
            for(int i=0;i<120;i++)
            {
                if(closed || exiting) throw new OperationCanceledException();
                if(!bulk && !rows.Any(r=>r.Busy) && !docks.Values.Any(d=>d.HasTransfer) && !planner.HasUnacknowledged) return;
                await Task.Delay(250);
            }
            throw new InvalidOperationException("数据仍在同步或等待接收。请打开对应账号的助手页面完成接收后重试。");
        }
        private void OpenUpdates(bool install=false)
        {
            if (closed || exiting) return;
            if (updateDialog!=null) { updateDialog.Activate(); return; }
            if (!IsVisible) ShowLauncher();
            if (!IsEnabled) return;
            updateNotice?.Close();
            updateDialog=new UpdateDialog(this,updates,install);
            try { updateDialog.ShowDialog(); }
            finally { updateDialog=null; }
        }

        private void FitBanner()
        {
            double height = Math.Max(144, Math.Min(Math.Min(ActualHeight - 400, 340), Math.Round(ActualWidth * 94 / 430)));
            BannerHeight.Height = new GridLength(height);
            double width = Math.Min(ActualWidth, Math.Round(height * 5.4));
            Sky.Width = width;
            double inset = Math.Max(26, (ActualWidth - Math.Min(1100, width - 52)) / 2);
            Brand.Margin = new Thickness(inset, 0, 0, 0);
            if (ActualWidth > width)
            {
                var mask = new LinearGradientBrush { StartPoint = new Point(0,0), EndPoint = new Point(1,0) };
                mask.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
                mask.GradientStops.Add(new GradientStop(Colors.Black, .075));
                mask.GradientStops.Add(new GradientStop(Colors.Black, .93));
                mask.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
                mask.Freeze();
                Sky.OpacityMask = mask;
            }
            else Sky.OpacityMask = null;
        }
        private void SessionEnding(object sender, SessionEndingCancelEventArgs e)
        {
            // Never veto Windows sign-out or shutdown.
            if (!e.Cancel) exiting = true;
        }

        private void ExitFromTray()
        {
            if (closed || exiting) return;
            if(updates.Installing && !updates.Restarting){ updateDialog?.Activate(); return; }
            exiting = true;
            if(updates.Restarting) updateDialog?.Close();
            Close();
        }

        private void OnClosed(object sender, EventArgs e)
        {
            closed = true;
            Application.Current.SessionEnding -= SessionEnding;
            releaseTimer.Stop();
            updateNotice?.Close();
            updates.Dispose();
            timer.Stop();
            foreach (var dock in docks.Values) if (!dock.Ended) dock.Close();
            docks.Clear();
            planner.Dispose();
            if (awake) Native.KeepSystemAwake(false);
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Dispose();
            trayIcon?.Dispose();
        }
        internal static void DarkTitle(Window w)
        {
            int enabled = 1;
            Native.DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 20, ref enabled, sizeof(int));
        }
        private void ToTray()
        {
            if (closed || exiting || !IsVisible) return;
            Hide();
            if (!notified)
            {
                notified = true;
                tray.ShowBalloonTip(2600, "MintDock 仍在运行", "左键点击托盘图标恢复窗口，右键选择「退出」可关闭启动器。", Forms.ToolTipIcon.Info);
            }
        }
        internal void ShowLauncher()
        {
            if (closed || exiting) return;
            if (WindowState == WindowState.Minimized) WindowState = restoreState;
            if (!IsVisible) Show();
            Activate();
            _ = UpdateAsync();
        }
        private void Hide_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Close_Click(object sender, RoutedEventArgs e) => Close();
        private void Size_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        private void Warn(string message) => MessageBox.Show(this, message, "MintDock", MessageBoxButton.OK, MessageBoxImage.Warning);
        private void UpdateDock(Row row)
        {
            string id = row.Account.Id;
            var current = row.Current;
            if (docks.TryGetValue(id,out var prior))
            {
                if (!prior.Ended && current != null && current.Windows.Contains(prior.Target)) return;
                docks.Remove(id);
                if (!prior.Ended) prior.Close();
            }
            if (!row.Running || current.AppMode || row.Closing || current.Minimized) return;
            try
            {
                planner.Url(id);
                var dock = new GameDock(row,current.Windows[0],planner,browser,ShowLauncher);
                dock.OfferRepair = message => OfferBookmarkRepair(row,message);
                try { dock.Attach(); docks.Add(id,dock); }
                catch { if (!dock.Ended) dock.Close(); throw; }
            }
            catch(Exception ex) { error = "未能连接助手侧栏。" + ex.GetBaseException().Message; }
        }
        private bool Confirm(string message) => MessageBox.Show(this, message, "MintDock", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        private async Task UpdateAsync()
        {
            if (refreshing) { pendingRefresh = true; return; }
            refreshing = true;
            try
            {
                var data = await Task.Run(browser.Scan);
                if (closed) return;
                error = null;
                foreach (var row in rows)
                {
                    bool wasBusy = row.WaitUntil != default;
                    data.TryGetValue(row.Account.Id, out var current);
                    row.Current = current;
                    row.Unavailable = browser.Exe == null;
                    if (wasBusy && (row.Closing ? current == null : row.Running))
                    {
                        row.WaitUntil = default;
                        row.Closing = false;
                        row.Error = null;
                    }
                    else if (wasBusy && !row.Busy)
                    {
                        row.Error = row.Closing ? (row.Running ? "仍在运行，请检查弹窗" : null) : "未找到窗口，请重试";
                        row.WaitUntil = default;
                        row.Closing = false;
                    }
                    else if (!wasBusy && ((row.Running && !row.Closing) || (current == null && row.Error?.StartsWith("仍") == true)))
                        row.Error = null;
                    row.Refresh();
                    UpdateDock(row);
                }
                data.TryGetValue(Browser.Lab, out diagnostics);
                if (diagnostics?.Visible == true) testStarting = default;
                else if (testStarting != default && testStarting <= DateTime.UtcNow)
                { error = "未找到测试窗口，请检查 Edge 是否被系统阻止。"; testStarting = default; }
            }
            catch (Exception ex)
            {
                if (closed) return;
                error = "无法核对 Edge 进程，已暂停启动。请检查 Windows 管理服务。" + ex.GetBaseException().Message;
                foreach (var row in rows) { row.Unavailable = true; row.Refresh(); }
            }
            finally
            {
                refreshing = false;
                if (!closed)
                {
                    RenderSummary();
                    if (pendingRefresh) { pendingRefresh = false; _ = UpdateAsync(); }
                }
            }
        }

        private void RenderSummary()
        {
            int n = rows.Count(r => r.Running);
            Counter.Text = $"已打开 {n} / {rows.Count}";
            Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ArchiveList.Visibility = store.All.Any(a => a.Archived) ? Visibility.Visible : Visibility.Collapsed;
            bool available = browser.Exe != null && !rows.Any(r => r.Unavailable);
            Health.Text = browser.Exe == null ? "未找到 Edge" : available ? "Edge 就绪" : (error == null ? "正在检查 Edge" : "检测失败");
            HealthDot.Fill = (Brush)FindResource(available ? "Mint" : "Amber");
            OpenAll.IsEnabled = available && !bulk && rows.Any(r => !r.Running && r.CanLaunch);
            Test.IsEnabled = available && testStarting <= DateTime.UtcNow;
            int keepWindows = rows.Count(r => r.Running && r.Current.Keep);
            bool request = keepWindows > 0 || diagnostics?.Visible == true;
            if (request != awake && Native.KeepSystemAwake(request)) awake = request;
            string message = error;
            if (request != awake) message = "系统防睡眠请求未成功，请检查电源设置。";
            else if (browser.Exe == null) message = "未找到 Microsoft Edge，请安装或修复 Edge 后重新启动。";
            Alert.Text = message;
            Alert.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
            PowerTitle.Text = awake ? (keepWindows == 0 ? "正在进行锁屏测试" :
                $"{keepWindows} 个窗口已开启「保持在线」") : "保持在线与锁屏";
            Hint.Text = rows.Any(r => r.Running && r.Minimized && r.Current.Keep)
                ? "游戏窗口已最小化，可能暂停。请还原窗口，或选择「··· → 放到后台」。"
                : awake ? "锁屏前请选中游戏分页，勿最小化。切到助手页面时游戏可能离线。"
                        : "游戏和助手在同一个 Edge 窗口。选中游戏分页后，点左侧「同步数据」。";
            timer.Interval = TimeSpan.FromMilliseconds(rows.Any(r => r.Busy) || testStarting > DateTime.UtcNow ? 850 : 3500);
        }

        private async Task OpenAsync(Row row)
        {
            if (!row.CanLaunch) return;
            row.Error = null;
            row.WaitUntil = DateTime.UtcNow.AddSeconds(18);
            row.Refresh();
            RenderSummary();
            try
            {
                string id = row.Account.Id;
                bool keep = row.Keep;
                var all = await Task.Run(browser.Scan);
                if (closed) return;
                if (all.TryGetValue(id, out var closing) && !closing.Visible)
                {
                    // Closing the last window doesn't synchronously exit the browser.
                    await Task.Delay(750);
                    all = await Task.Run(browser.Scan);
                    if (closed) return;
                }
                if (all.TryGetValue(id, out var instance))
                {
                    if (instance.Visible) { instance.Activate(); return; }
                    if (instance.Keep != keep)
                        throw new InvalidOperationException("该账号的 Edge 进程仍在后台，旧参数尚未释放。请稍后再打开，或检查 Edge 的后台应用设置。");
                }
                // Reopening an ordinary profile must not discard a transfer still
                // waiting for the assistant tab. Actual opt-out clears it immediately.
                if(row.Account.PublicCard) planner.AllowCard(id,true);
                string url = planner.Url(id);
                browser.Launch(id, keep, url, folder =>
                {
                    var expected = row.Account.PublicCard ? DockExport.CardBookmark(id) : DockExport.Bookmark(id);
                    if (instance == null) DockExport.Prepare(folder,id,expected,()=>browser.Scan().ContainsKey(id));
                    else
                    {
                        var status = DockExport.Inspect(folder,id,expected);
                        if (status != DockExport.FavoriteState.Ready)
                            throw new InvalidOperationException("此账号的 Edge 仍在后台，暂时无法更新收藏栏。" + DockExport.Guidance(status));
                    }
                });
            }
            catch (Exception ex)
            {
                row.WaitUntil = default;
                row.Error = "启动失败，请重试";
                Warn(ex.GetBaseException().Message);
            }
            finally { if (!closed) await UpdateAsync(); }
        }
        private async void Open_Click(object sender, RoutedEventArgs e) => await OpenAsync((Row)((Button)sender).DataContext);
        private async void OpenAll_Click(object sender, RoutedEventArgs e)
        {
            if (bulk) return;
            bulk = true;
            try
            {
                foreach (var row in rows.ToList())
                {
                    if (closed) break;
                    if (!rows.Contains(row) || row.Running || !row.CanLaunch) continue;
                    await OpenAsync(row);
                    if (row.Error != null) break;
                }
            }
            finally { bulk = false; if (!closed) RenderSummary(); }
        }

        private async void Test_Click(object sender, RoutedEventArgs e)
        {
            if (testStarting > DateTime.UtcNow) return;
            testStarting = DateTime.UtcNow.AddSeconds(18);
            RenderSummary();
            try
            {
                var sessions = await Task.Run(browser.Scan);
                if (closed) return;
                if (sessions.TryGetValue(Browser.Lab, out var diag) && diag.Visible) diag.Activate();
                else browser.Launch(Browser.Lab, true);
            }
            catch (Exception ex) { testStarting = default; Warn(ex.GetBaseException().Message); }
            finally { if (!closed) await UpdateAsync(); }
        }

        private bool SaveOrUndo(Action undo)
        {
            try { store.Save(); return true; }
            catch (Exception ex)
            {
                undo();
                Warn("未能保存，已恢复原设置。\n" + ex.GetBaseException().Message);
                return false;
            }
        }
        private void Keep_Click(object sender, RoutedEventArgs e)
        {
            var control = (CheckBox)sender;
            var row = (Row)control.DataContext;
            bool old = row.Account.Keep;
            row.Account.Keep = control.IsChecked == true;
            SaveOrUndo(() => row.Account.Keep = old);
            row.Refresh();
            RenderSummary();
        }

        private void Add_Click(object sender, RoutedEventArgs e) => Edit(null);
        private void Edit(Row row)
        {
            var dialog = new AccountDialog(this, store, row?.Account);
            if (dialog.ShowDialog() != true) return;
            if (row != null)
            {
                string old = row.Name;
                row.Account.Name = dialog.Result;
                SaveOrUndo(() => row.Account.Name = old);
                row.Refresh();
            }
            else
            {
                var account = new Account(dialog.Result, store.All.Count % 6);
                store.All.Add(account);
                if (SaveOrUndo(() => store.All.Remove(account)))
                {
                    var item = new Row(account);
                    rows.Add(item);
                    Dispatcher.BeginInvoke(new Action(() => (Rows.ItemContainerGenerator.ContainerFromItem(item) as FrameworkElement)?.BringIntoView()));
                }
            }
            RenderSummary();
        }

        private static void MenuItemFor(ContextMenu menu, string title, Action run, bool enabled = true)
        {
            var item = new MenuItem { Header = title, IsEnabled = enabled, Padding = new Thickness(9,6,9,6),
                Style = (Style)Application.Current.FindResource("PopItem") };
            item.Click += (s, e) => run();
            menu.Items.Add(item);
        }
        private static ContextMenu MakeMenu(Button owner) => new ContextMenu
        {
            PlacementTarget = owner, Placement = PlacementMode.Bottom, MinWidth = 160, FontSize = 14,
            Style = (Style)Application.Current.FindResource("PopMenu")
        };
        private void Options_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            var row = (Row)button.DataContext;
            var menu = MakeMenu(button);
            MenuItemFor(menu, "重命名", () => Edit(row));
            MenuItemFor(menu, "修复同步书签", () => RepairBookmark(row), !row.Busy && !bulk);
            MenuItemFor(menu, row.Account.PublicCard ? "关闭公开名片同步" : "开启公开名片同步",
                () => TogglePublicCard(row), !row.Running && !row.Busy && !row.Unavailable && !bulk);
            MenuItemFor(menu, "重新打开助手页面", () =>
            {
                try { browser.OpenPlanner(row.Account.Id,planner.Url(row.Account.Id)); }
                catch(Exception ex) { Warn(ex.GetBaseException().Message); }
            }, row.Running && !row.Busy && !row.Current.AppMode);
            MenuItemFor(menu, "放到后台", () => SendBehind(row), row.Running && !row.Busy);
            MenuItemFor(menu, "关闭此账号窗口", () => CloseGame(row), row.Running && !row.Busy);
            MenuItemFor(menu, "归档账号", () => Archive(row), !row.Running && !row.Busy && !row.Unavailable);
            menu.IsOpen = true;
        }

        private BookmarkRepairDialog repairDialog;
        private void OfferBookmarkRepair(Row row, string message)
        {
            if (closed || exiting || repairDialog != null || !rows.Contains(row) || !IsEnabled) return;
            // The game window can close during the prompt. Own it from the launcher.
            try
            {
                ShowLauncher();
                repairDialog = new BookmarkRepairDialog(this,row.Name,message,() => ApplyBookmarkRepair(row,false));
                repairDialog.ShowDialog();
            }
            catch (Exception ex) { if (!closed && !exiting) Warn(ex.GetBaseException().Message); }
            finally { repairDialog = null; }
        }
        private void RepairBookmark(Row row)
        {
            try
            {
                if (!ApplyBookmarkRepair(row,true)) return;
                MessageBox.Show(this, "已确认 PC Box 在此账号收藏栏首位。请从启动器打开游戏，再点「同步数据」。",
                    "MintDock", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { Warn(ex.GetBaseException().Message); }
        }
        private bool ApplyBookmarkRepair(Row row, bool ask)
        {
            if (closed || exiting || !rows.Contains(row) || row.Busy || bulk)
                throw new InvalidOperationException("账号状态已变化，请稍后重试。");
            var id = row.Account.Id;
            var folder = store.Folder(row.Account);
            if (!System.IO.Directory.Exists(folder))
                throw new InvalidOperationException("找不到此账号的专用目录。请核对账号，首次使用时请从启动器打开游戏。");
            if (browser.Scan().ContainsKey(id))
                throw new InvalidOperationException("这个账号的专用 Edge 仍在运行。请先保存游戏，关闭该账号的所有窗口，等后台进程退出后再修复。无需退出日常使用的 Edge。");
            if (row.Unavailable)
                throw new InvalidOperationException("无法确认账号状态，请稍后再试。");
            if (ask && !Confirm("将「" + row.Name + "」的 PC Box 同步书签补到收藏栏首位？\n只调整本账号的同步书签，写入前会备份已有收藏夹。")) return false;
            Browser.CheckFolder(store.Root);
            Browser.CheckFolder(store.Browsers);
            var expected = row.Account.PublicCard ? DockExport.CardBookmark(id) : DockExport.Bookmark(id);
            DockExport.RepairClosed(folder,id,expected,() =>
                closed || exiting || !rows.Contains(row) || row.Busy || bulk ||
                row.Unavailable || browser.Scan().ContainsKey(id));
            return true;
        }

        private void TogglePublicCard(Row row)
        {
            if (row.Running || row.Busy || row.Unavailable || bulk) return;
            var account = row.Account;
            bool next = !account.PublicCard;
            if (next && !Confirm("为「" + row.Name + "」的专用浏览器开启公开名片同步？\n下次启动后，每次点「同步数据」或使用 PC Box 书签都会把当前游戏账号的昵称、四位公开编号及可识别的头像与框写入临时 JSON，在本机助手保存。请勿分享文件。换游戏账号也会继续生效。\n可在这里关闭，关闭后重新同步可清除旧名片。")) return;
            try
            {
                // Only use a closed, launcher-owned profile. Disabling restores the
                // non-card favorite before reporting that consent was removed.
                if (browser.Scan().ContainsKey(account.Id))
                    throw new InvalidOperationException("请先退出这个账号的专用 Edge 以及其后台进程。");
                if (!next)
                {
                    var folder = store.Folder(account);
                    if (System.IO.File.Exists(System.IO.Path.Combine(folder, "Default", "Bookmarks")))
                    {
                        Browser.CheckFolder(store.Root);
                        Browser.CheckFolder(store.Browsers);
                        DockExport.Prepare(folder, account.Id, DockExport.Bookmark(account.Id),()=>browser.Scan().ContainsKey(account.Id));
                    }
                }
                account.PublicCard = next;
                if (SaveOrUndo(() => account.PublicCard = !next))
                    planner.AllowCard(account.Id, next);
            }
            catch (Exception ex) { Warn(ex.GetBaseException().Message); }
        }
        private void SendBehind(Row row)
        {
            var active = row.Current;
            if (active == null) return;
            foreach (var window in active.Windows)
                if (Native.BelongsTo(window, active.Pid)) Native.SendToBack(window);
            _ = UpdateAsync();
        }
        private async void CloseGame(Row row)
        {
            if (!row.Running || row.Busy) return;
            int pid = row.Current.Pid;
            if (!Confirm("关闭「" + row.Name + "」的所有专用 Edge 窗口？\n请先确认游戏进度已保存。其他账号不会被关闭。")) return;
            row.Closing = true;
            row.WaitUntil = DateTime.UtcNow.AddSeconds(12);
            row.Refresh();
            try { await Task.Run(() => browser.RequestClose(row.Account.Id, pid)); }
            catch (Exception ex) { row.WaitUntil = default; row.Closing = false; Warn(ex.GetBaseException().Message); }
            await UpdateAsync();
        }

        private void Archive(Row row)
        {
            if (row.Running || row.Busy || !Confirm("归档「" + row.Name + "」？\n浏览器数据和登录状态会保留，可从「已归档的账号」恢复。")) return;
            row.Account.Archived = true;
            if (SaveOrUndo(() => row.Account.Archived = false)) rows.Remove(row);
            RenderSummary();
        }

        private void ArchiveList_Click(object sender, RoutedEventArgs e)
        {
            var menu = MakeMenu((Button)sender);
            foreach (var acc in store.All.Where(a => a.Archived))
                MenuItemFor(menu, "恢复 " + acc.Name.Replace("_","__"), () =>
                {
                    acc.Archived = false;
                    if (SaveOrUndo(() => acc.Archived = true)) rows.Add(new Row(acc));
                    RenderSummary();
                    _ = UpdateAsync();
                });
            menu.IsOpen = true;
        }
    }
}
