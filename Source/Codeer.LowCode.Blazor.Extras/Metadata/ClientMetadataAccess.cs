using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.RequestInterfaces;
using Codeer.LowCode.Blazor.Script;
using CoreServices = Codeer.LowCode.Blazor.RequestInterfaces.Services;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>
    /// 現在のユーザーの権限の判定 (ブラウザ)。画面が項目を出す・入力欄にするのを決めているのと同じ、本体の判定に聞く (サーバーには問い合わせない)。
    /// 項目の判定は、本体がモジュールを作るときにだけ行うので、権限の設定と項目の名前だけを持つ空のモジュールを作って読む。
    /// 実際のモジュールは作らない (初期化のスクリプトや、一覧・候補の読み出しが動く)。
    /// </summary>
    internal sealed class ClientMetadataAccess(CoreServices services) : IMetadataAccess
    {
        readonly Dictionary<string, Module> _probes = [];

        public Task<bool> CanReadAsync(ModuleDesign module) => Task.FromResult(module.HasUserReadPermission(services));

        //書き込みの条件を読む条件として聞く (公開の判定は読む方だけ。当て方はどちらも同じ)
        public Task<bool> CanWriteAsync(ModuleDesign module)
            => Task.FromResult(new ModuleDesign { Name = module.Name, UserReadCondition = module.UserWriteCondition }.HasUserReadPermission(services));

        public async Task<bool> CanReadAsync(ModuleDesign module, FieldDesignBase field) => (await FindAsync(module, field))?.HasUserReadPermission ?? true;

        public async Task<bool> CanWriteAsync(ModuleDesign module, FieldDesignBase field) => (await FindAsync(module, field))?.HasUserWritePermission ?? true;

        async Task<FieldBase?> FindAsync(ModuleDesign module, FieldDesignBase field)
        {
            if (!_probes.TryGetValue(module.Name, out var probe)) _probes[module.Name] = probe = await CreateProbeAsync(module);
            return probe.GetFields().FirstOrDefault(e => e.Design.Name == field.Name);
        }

        async Task<Module> CreateProbeAsync(ModuleDesign module)
        {
            //名前は空にする (名前で結び付くカスタムコードを動かさない)。Id があると新しいレコードになり、行の条件は「できる」になる
            var probe = new ModuleDesign { Fields = { new IdFieldDesign { Name = SystemFieldNames.Id } } };
            foreach (var field in module.Fields.Where(e => e.Name != SystemFieldNames.Id))
                probe.Fields.Add(field is PermissionFieldDesign or JsonFieldDesign ? field : new TextFieldDesign { Name = field.Name, DbColumn = JsonNodes.Column(field, module) });

            var app = services.AppInfoService;
            var design = app.GetDesignData();
            var probeServices = new CoreServices(services.Provider, new ProbeAppInfo(app, new DesignData { AppSettings = design.AppSettings, Modules = new ProbeModules(design.Modules, probe) }),
                services.ModuleDataService, services.NavigationService, new NoUI(), services.Logger);
            return await ModuleCreationService.CreateModuleAsync(probeServices, new ModuleData());
        }

        //空の名前で、判定用の設計を返す
        sealed class ProbeModules(IModuleDesigns designs, ModuleDesign probe) : IModuleDesigns
        {
            public List<string> GetModuleNames() => designs.GetModuleNames();
            public ModuleDesign? Find(string name) => string.IsNullOrEmpty(name) ? probe : designs.Find(name);
            public IModuleDesigns Clone() => new ProbeModules(designs, probe);
        }

        sealed class ProbeAppInfo(IAppInfoService app, DesignData design) : IAppInfoService
        {
            readonly ScriptRuntimeTypeManager _types = new();
            public string CurrentUserId => app.CurrentUserId;
            public ModuleData? CurrentUserData => app.CurrentUserData;
            public ScriptRuntimeTypeManager GetScriptRuntimeTypeManager() => _types;
            public Task<MemoryStream?> GetResourceAsync(string resourcePath) => Task.FromResult<MemoryStream?>(null);
            public DesignData GetDesignData() => design;
        }

        //画面の IUIService は、最後に組み立てた Services を覚える。渡すと画面のダイアログが判定用の方へ向くので、何もしないものを渡す
        sealed class NoUI : IUIService
        {
            public Task CloseDialog(Module moduleData, string button) => Task.CompletedTask;
            public Task ClosePanel(Module module, string button) => Task.CompletedTask;
            public Task ClosePopup(Module module, string button) => Task.CompletedTask;
            public Task<string> ShowDialog(Module moduleData, Blazor.Components.Dialog.DialogButton[] buttons) => Task.FromResult(string.Empty);
            public Task<string> ShowPopup(Module moduleData, int x, int y, Blazor.Components.Dialog.DialogButton[] buttons) => Task.FromResult(string.Empty);
            public Task<string> ShowPanel(Module moduleData, Blazor.Components.Dialog.DialogButton[] buttons, Blazor.Components.Dialog.PanelAlignment alignment) => Task.FromResult(string.Empty);
            public Task<string> ShowMessageBox(string title, string message, Blazor.Components.Dialog.DialogButton[] buttons) => Task.FromResult(string.Empty);
            public Task<bool> DownloadFile(MemoryStream stream, string name) => Task.FromResult(false);
            public Task NotifySuccess(string message) => Task.CompletedTask;
            public Task NotifyError(string message) => Task.CompletedTask;
        }
    }
}
