using Codeer.LowCode.Blazor.Repository.Design;
using MahApps.Metro.Controls;
using System.Windows;

namespace Codeer.LowCode.Blazor.Extras.Designer.Setup
{
    /// <summary>API アクセス許可のセットアップのオプション入力ダイアログ。</summary>
    public partial class ApiAccessSetupWindow : MetroWindow
    {
        ApiAccessSetupOptions? _result;

        ApiAccessSetupWindow(ModuleDesign userModule)
        {
            InitializeComponent();

            Title = Properties.Resources.SetupMenuApiAccess;
            _labelUserModule.Text = Properties.Resources.SetupUserModule;
            _labelAdminField.Text = Properties.Resources.SetupApiAccessAdminField;

            //足す先はログインユーザーのモジュールに決まっているので、選ばせない (表示だけ)
            _textUserModule.Text = userModule.Name;

            _comboAdminField.Items.Add(Properties.Resources.SetupApiAccessNoAdminField);
            foreach (var field in userModule.Fields.OfType<BooleanFieldDesign>()) _comboAdminField.Items.Add(field.Name);
            _comboAdminField.SelectedIndex = 0;

            _labelItems.Text = Properties.Resources.SetupApiAccessItems;
            _checkUseKey.Content = Properties.Resources.SetupApiAccessUseKey;
            _checkUseLogin.Content = Properties.Resources.SetupApiAccessUseLogin;
            _checkUseRest.Content = Properties.Resources.SetupApiAccessUseRest;
            _checkUseMcp.Content = Properties.Resources.SetupApiAccessUseMcp;
            _checkUseWrite.Content = Properties.Resources.SetupApiAccessUseWrite;
        }

        //つなぎ方 (キー・ログイン) と口 (REST・MCP) は、1 つずつ要る
        void ItemChanged(object sender, RoutedEventArgs e)
        {
            if (_buttonOk == null) return;
            _buttonOk.IsEnabled = (_checkUseKey.IsChecked == true || _checkUseLogin.IsChecked == true) && (_checkUseRest.IsChecked == true || _checkUseMcp.IsChecked == true);
        }

        internal static ApiAccessSetupOptions? ShowDialog(ModuleDesign userModule)
        {
            var window = new ApiAccessSetupWindow(userModule)
            {
                Owner = Application.Current.MainWindow,
            };
            window.ShowDialog();
            return window._result;
        }

        void OkClick(object sender, RoutedEventArgs e)
        {
            _result = new ApiAccessSetupOptions
            {
                AdminField = _comboAdminField.SelectedIndex <= 0 ? string.Empty : (string)_comboAdminField.SelectedItem,
                UseKey = _checkUseKey.IsChecked == true,
                UseLogin = _checkUseLogin.IsChecked == true,
                UseRest = _checkUseRest.IsChecked == true,
                UseMcp = _checkUseMcp.IsChecked == true,
                UseWrite = _checkUseWrite.IsChecked == true,
            };
            Close();
        }
    }
}
