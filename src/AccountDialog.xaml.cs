using System;
using System.Windows;

namespace PokeCatchLauncher
{
    public partial class AccountDialog : Window
    {
        private readonly AccountStore store;
        private readonly Account current;
        public string Result { get; private set; }

        internal AccountDialog(Window owner, AccountStore store, Account current)
        {
            InitializeComponent();
            Owner = owner;
            this.store = store;
            this.current = current;
            SourceInitialized += (s,e) => MainWindow.DarkTitle(this);
            if (current != null)
            {
                Title = "重命名账号";
                Info.Text = "只修改启动器中的名称，原有浏览器数据和登录状态会保留。";
                Input.Text = current.Name;
                ApplyButton.Content = "保存";
            }
            else
            {
                Info.Text = "名称仅用于区分窗口。首次打开时，在官网选择 Google 或 Discord 登录，无需在这里输入密码。";
                Input.Text = "账号 " + (store.All.Count + 1);
            }
            Loaded += (s,e) => { Input.Focus(); Input.SelectAll(); };
        }
        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Result = Input.Text.Trim();
                store.Validate(Result, current);
                DialogResult = true;
            }
            catch (Exception ex) { Problem.Text = ex.Message; Input.Focus(); }
        }
    }
}
