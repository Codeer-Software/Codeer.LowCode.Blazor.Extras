using Codeer.LowCode.Blazor.Designer.Extensibility;
using Codeer.LowCode.Blazor.Designer.Views.Windows;

namespace Codeer.LowCode.Blazor.Extras.Designer.Setup
{
    /// <summary>
    /// Extras のセットアップメニュー (Tools 配下)。
    /// アプリの OnStartup で base.OnStartup(e) の後に ExtrasDesignerInitializer.Setup(DesignerEnvironment)
    /// を呼ぶと登録される (DesignerStandard.Setup と同じタイミング)。
    /// </summary>
    public static class ExtrasSetupMenus
    {
        public static void AddAll(DesignerEnvironment env)
        {
            AddApprovalFlowSetup(env);
            AddMailSetup(env);
            AddEditHistorySetup(env);
            AddAuditLogSetup(env);
            AddTagSetup(env);
            AddApiAccessSetup(env);
        }

        /// <summary>Tools &gt; タグのセットアップ。タグ付けモジュールの生成と、対象モジュールへの TagField の追加。</summary>
        public static void AddTagSetup(DesignerEnvironment env)
            => env.AddMainMenu(() => RunTagSetup(env), "Tools", Properties.Resources.SetupMenuTag);

        static void RunTagSetup(DesignerEnvironment env)
        {
            if (string.IsNullOrEmpty(env.CurrentFileDirectory)) return;
            try
            {
                var designData = env.GetDesignData();
                var dataSources = env.GetDesignerSettings().DataSources;

                var options = TagSetupWindow.ShowDialog(designData);
                if (options == null) return;

                //データソースはタグを付けるモジュールと同じ (空なら既定)
                var targetDataSource = designData.Modules.Find(options.TargetModuleName)?.DataSourceName;
                var dataSource = string.IsNullOrEmpty(targetDataSource) ? dataSources.First() : dataSources.First(e => e.Name == targetDataSource);
                var result = TagSetupService.Run(designData, env.CurrentFileDirectory, options,
                    dataSource.DataSourceType, env.GetDbInfo(dataSource.Name));

                SetupResultWindow.ShowResult(env, dataSource, result);
            }
            catch (Exception ex)
            {
                MessageWindow.Show(ex.Message, "Error");
            }
        }

        /// <summary>Tools &gt; 承認フローのセットアップ。承認モジュール群 (フロー系 + 経路マスタ) の生成。</summary>
        public static void AddApprovalFlowSetup(DesignerEnvironment env)
            => env.AddMainMenu(() => RunApprovalSetup(env), "Tools", Properties.Resources.SetupMenuApprovalFlow);

        /// <summary>Tools &gt; メールのセットアップ。送信履歴モジュール・サーバー設定の案内。</summary>
        public static void AddMailSetup(DesignerEnvironment env)
            => env.AddMainMenu(() => RunMailSetup(env), "Tools", Properties.Resources.SetupMenuMail);

        /// <summary>Tools &gt; 編集履歴のセットアップ。履歴モジュール (契約・復活ボタン・対象リンク同梱) と対象モジュール enum の生成。</summary>
        public static void AddEditHistorySetup(DesignerEnvironment env)
            => env.AddMainMenu(() => RunEditHistorySetup(env), "Tools", Properties.Resources.SetupMenuEditHistory);

        /// <summary>Tools &gt; 監査ログのセットアップ。閲覧モジュールの生成とテーブル作成 DDL (日時のインデックス込み)。</summary>
        public static void AddAuditLogSetup(DesignerEnvironment env)
            => env.AddMainMenu(() => RunAuditLogSetup(env), "Tools", Properties.Resources.SetupMenuAuditLog);

        static void RunAuditLogSetup(DesignerEnvironment env)
        {
            if (string.IsNullOrEmpty(env.CurrentFileDirectory)) return;
            try
            {
                var designData = env.GetDesignData();
                var dataSources = env.GetDesignerSettings().DataSources;

                var options = AuditLogSetupWindow.ShowDialog(designData, dataSources.Select(e => e.Name).ToList());
                if (options == null) return;

                var dataSource = dataSources.First(e => e.Name == options.DataSourceName);
                var result = AuditLogSetupService.Run(designData, env.CurrentFileDirectory, options,
                    dataSource.DataSourceType, env.GetDbInfo(dataSource.Name));

                SetupResultWindow.ShowResult(env, dataSource, result);
            }
            catch (Exception ex)
            {
                MessageWindow.Show(ex.Message, "Error");
            }
        }

        /// <summary>Tools &gt; API アクセス許可のセットアップ。ログインユーザーのモジュールへの許可の項目の追加と、列を足す DDL (クライアント ID の一意制約込み)。</summary>
        public static void AddApiAccessSetup(DesignerEnvironment env)
            => env.AddMainMenu(() => RunApiAccessSetup(env), "Tools", Properties.Resources.SetupMenuApiAccess);

        static void RunApiAccessSetup(DesignerEnvironment env)
        {
            if (string.IsNullOrEmpty(env.CurrentFileDirectory)) return;
            try
            {
                var designData = env.GetDesignData();
                var dataSources = env.GetDesignerSettings().DataSources;

                //ログインユーザーのモジュールが決まっていなければ例外 (ダイアログは出さない)
                var userModule = ApiAccessSetupService.GetLoginUserModule(designData);
                var dataSource = dataSources.FirstOrDefault(e => e.Name == userModule.DataSourceName)
                    ?? throw new InvalidOperationException($"Data source '{userModule.DataSourceName}' of module '{userModule.Name}' is not found in the designer settings.");
                var options = ApiAccessSetupWindow.ShowDialog(userModule);
                if (options == null) return;

                var result = ApiAccessSetupService.Run(designData, env.CurrentFileDirectory, options,
                    dataSource.DataSourceType, env.GetDbInfo(dataSource.Name));

                SetupResultWindow.ShowResult(env, dataSource, result);
            }
            catch (Exception ex)
            {
                MessageWindow.Show(ex.Message, "Error");
            }
        }

        static void RunApprovalSetup(DesignerEnvironment env)
        {
            if (string.IsNullOrEmpty(env.CurrentFileDirectory)) return;
            try
            {
                var designData = env.GetDesignData();
                var dataSources = env.GetDesignerSettings().DataSources;

                var options = ApprovalSetupWindow.ShowDialog(designData, dataSources.Select(e => e.Name).ToList());
                if (options == null) return;

                var dataSource = dataSources.First(e => e.Name == options.DataSourceName);
                var result = ApprovalFlowSetupService.Run(designData, env.CurrentFileDirectory, options,
                    dataSource.DataSourceType, env.GetDbInfo(dataSource.Name));

                SetupResultWindow.ShowResult(env, dataSource, result);
            }
            catch (Exception ex)
            {
                MessageWindow.Show(ex.Message, "Error");
            }
        }

        static void RunEditHistorySetup(DesignerEnvironment env)
        {
            if (string.IsNullOrEmpty(env.CurrentFileDirectory)) return;
            try
            {
                var designData = env.GetDesignData();
                var dataSources = env.GetDesignerSettings().DataSources;

                var options = EditHistorySetupWindow.ShowDialog(designData, dataSources.Select(e => e.Name).ToList());
                if (options == null) return;

                var dataSource = dataSources.First(e => e.Name == options.DataSourceName);
                var result = EditHistorySetupService.Run(designData, env.CurrentFileDirectory, options,
                    dataSource.DataSourceType, env.GetDbInfo(dataSource.Name));

                SetupResultWindow.ShowResult(env, dataSource, result);
            }
            catch (Exception ex)
            {
                MessageWindow.Show(ex.Message, "Error");
            }
        }

        static void RunMailSetup(DesignerEnvironment env)
        {
            if (string.IsNullOrEmpty(env.CurrentFileDirectory)) return;
            try
            {
                var designData = env.GetDesignData();
                var dataSources = env.GetDesignerSettings().DataSources;

                var options = MailSetupWindow.ShowDialog(designData, dataSources.Select(e => e.Name).ToList());
                if (options == null) return;

                //履歴を作らないときデータソースは未選択のことがある (DDL 実行先は先頭のデータソース)
                var dataSource = dataSources.FirstOrDefault(e => e.Name == options.DataSourceName) ?? dataSources.First();
                var result = MailSetupService.Run(designData, env.CurrentFileDirectory, options,
                    dataSource.DataSourceType, env.GetDbInfo(dataSource.Name));

                SetupResultWindow.ShowResult(env, dataSource, result);
            }
            catch (Exception ex)
            {
                MessageWindow.Show(ex.Message, "Error");
            }
        }
    }
}
