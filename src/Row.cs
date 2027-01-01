using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace PokeCatchLauncher
{
    internal sealed class Row : INotifyPropertyChanged
    {
        internal readonly Account Account;
        internal Session Current;
        internal DateTime WaitUntil;
        internal string Error;
        internal bool Closing;
        internal bool Unavailable;
        public Row(Account a) { Account = a; }
        public string Name => Account.Name;
        public string Portrait => "pack://application:,,,/PokeCatchLauncher;component/Art/Buddy" + Account.Color + ".png";
        public string PortraitBase => new[] { "#1B393E", "#413039", "#1B3452", "#342A52", "#42283E", "#423A28" }[Account.Color];
        public string PortraitEdge => new[] { "#306256", "#69473B", "#335982", "#59457F", "#713F61", "#726036" }[Account.Color];
        public bool Keep => Account.Keep;
        public bool Running => Current?.Visible == true;
        public bool Pending => Current != null && Keep != Current.Keep;
        public bool Busy => WaitUntil > DateTime.UtcNow;
        public bool CanChange => !Busy;
        public bool CanLaunch => !Busy && !Unavailable;
        public bool Minimized => Running && Current.Minimized;
        public string Symbol => Running ? "\uE8A7" : "\uE768";
        public string ActionText => Busy ? (Closing ? "关闭中" : "启动中") :
            Running ? (Minimized ? "还原窗口" : "切回游戏") : "打开游戏";
        public string Status
        {
            get
            {
                if (Unavailable) return "无法确认 Edge 状态";
                if (Busy) return Closing ? "等待窗口关闭" : "正在启动 Edge";
                if (!string.IsNullOrEmpty(Error)) return Error;
                if (Pending) return Running ? "重开游戏窗口后生效" : "Edge 仍在后台，等待更新";
                if (!Running) return Current == null ? "未启动" : "窗口已关 · Edge 驻留";
                if (Minimized) return "已最小化 · 可能暂停";
                if (Current.AppMode) return "旧窗口 · 重开启用双分页";
                return "游戏与助手 · 窗口已打开";
            }
        }
        public string Detail => Pending ? "保持在线设置在该账号下次完整启动时更新。若 Edge 进程仍驻留，请等待其退出。"
            : Running ? "仅表示浏览器窗口状态，游戏登录和服务器连接需在游戏内确认。" : Status;
        public Brush StatusBrush => (Brush)Application.Current.FindResource(
            (Unavailable || Pending || Minimized || Error != null) ? "Amber" : Running ? "Mint" : "Sub");
        public event PropertyChangedEventHandler PropertyChanged;
        internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

}
