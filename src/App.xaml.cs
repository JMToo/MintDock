using System;
using System.IO;
using System.Threading;
using System.Windows;

namespace PokeCatchLauncher
{
    public partial class App : Application
    {
        private Mutex single;
        private EventWaitHandle requested;
        private RegisteredWaitHandle incoming;
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try
            {
                SelfUpdate.Warning = text => MessageBox.Show(text,"MintDock",MessageBoxButton.OK,MessageBoxImage.Warning);
                if (SelfUpdate.TryHandleStartup(e.Args)) { Shutdown(); return; }
                string key = @"Local\PokeCatchLauncher.V1." +
                    System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                requested = new EventWaitHandle(false, EventResetMode.AutoReset, key + ".Show");
                single = new Mutex(false, key, out bool first);
                if (!first)
                {
                    requested.Set();
                    Shutdown();
                    return;
                }
                var store = new AccountStore(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PokeCatchLauncher"));
                store.Load();
                BookmarkUpdates.Initialize(store.Root);
                var window = new MainWindow(store);
                window.ContentRendered += (s,_) => SelfUpdate.Ready();
                MainWindow = window;
                incoming = ThreadPool.RegisterWaitForSingleObject(requested,
                    (state, timedOut) => Dispatcher.BeginInvoke(new Action(window.ShowLauncher)), null, -1, false);
                window.Show();
            }
            catch (Exception ex)
            {
                if (SelfUpdate.IsPending) { Shutdown(1); return; }
                MessageBox.Show("启动器无法打开，现有浏览器数据不会被清除。\n\n" + ex.GetBaseException().Message,
                    "MintDock", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }
        protected override void OnExit(ExitEventArgs e)
        {
            incoming?.Unregister(null);
            single?.Dispose();
            requested?.Dispose();
            base.OnExit(e);
        }
    }
}
