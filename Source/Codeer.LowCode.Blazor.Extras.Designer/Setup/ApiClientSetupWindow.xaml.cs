using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository.Design;
using MahApps.Metro.Controls;
using System.Windows;

namespace Codeer.LowCode.Blazor.Extras.Designer.Setup
{
    /// <summary>API クライアントのセットアップのオプション入力ダイアログ。</summary>
    public partial class ApiClientSetupWindow : MetroWindow
    {
        readonly DesignData _designData;
        ApiClientSetupOptions? _result;

        ApiClientSetupWindow(DesignData designData, List<string> dataSourceNames)
        {
            InitializeComponent();
            _designData = designData;

            Title = Properties.Resources.SetupMenuApiClient;
            _labelModuleName.Text = Properties.Resources.SetupModuleName;
            _labelTableName.Text = Properties.Resources.SetupTableName;
            _labelDataSource.Text = Properties.Resources.SetupDataSource;
            _labelUserModule.Text = Properties.Resources.SetupUserModule;
            _labelUserNameField.Text = Properties.Resources.SetupUserNameField;
            _labelAdminField.Text = Properties.Resources.SetupApiClientAdminField;
            _checkPageFrame.Content = Properties.Resources.SetupPageFrame;

            var defaults = new ApiClientSetupOptions();
            _textModuleName.Text = defaults.ModuleName;
            _textTableName.Text = defaults.TableName;

            foreach (var name in dataSourceNames) _comboDataSource.Items.Add(name);
            if (_comboDataSource.Items.Count > 0) _comboDataSource.SelectedIndex = 0;

            var moduleNames = designData.Modules.GetModuleNames();
            foreach (var name in moduleNames) _comboUserModule.Items.Add(name);
            var userModule = SetupUi.CurrentUserModuleName(designData);
            _comboUserModule.SelectedItem = moduleNames.Contains(userModule) ? userModule : moduleNames.FirstOrDefault();
            _comboUserModule.SelectionChanged += (_, _) => FillUserFields();
            FillUserFields();
        }

        //選んだユーザーモジュールのフィールドを候補にする (ユーザーリンクの表示名・管理者を表すフィールド)
        void FillUserFields()
        {
            var module = _designData.Modules.Find((string?)_comboUserModule.SelectedItem ?? string.Empty);
            SetupUi.FillFields(_comboUserNameField, module, null, UserModuleFields.DefaultDisplayNameField(module));

            _comboAdminField.Items.Clear();
            _comboAdminField.Items.Add(Properties.Resources.SetupApiClientNoAdminField);
            foreach (var field in module?.Fields.OfType<BooleanFieldDesign>() ?? []) _comboAdminField.Items.Add(field.Name);
            _comboAdminField.SelectedIndex = 0;
        }

        internal static ApiClientSetupOptions? ShowDialog(DesignData designData, List<string> dataSourceNames)
        {
            var window = new ApiClientSetupWindow(designData, dataSourceNames)
            {
                Owner = Application.Current.MainWindow,
            };
            window.ShowDialog();
            return window._result;
        }

        void OkClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_textModuleName.Text) || string.IsNullOrWhiteSpace(_textTableName.Text)) return;
            if (_comboDataSource.SelectedItem == null || _comboUserModule.SelectedItem == null) return;
            if (_comboUserNameField.SelectedItem == null) return;

            _result = new ApiClientSetupOptions
            {
                ModuleName = _textModuleName.Text.Trim(),
                TableName = _textTableName.Text.Trim(),
                DataSourceName = (string)_comboDataSource.SelectedItem,
                UserModuleName = (string)_comboUserModule.SelectedItem,
                UserDisplayNameField = (string)_comboUserNameField.SelectedItem,
                AdminField = _comboAdminField.SelectedIndex <= 0 ? string.Empty : (string)_comboAdminField.SelectedItem,
                AddPageFrameLink = _checkPageFrame.IsChecked == true,
            };
            Close();
        }
    }
}
