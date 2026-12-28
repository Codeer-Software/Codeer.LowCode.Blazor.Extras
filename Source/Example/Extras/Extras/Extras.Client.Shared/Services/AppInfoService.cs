using Codeer.LowCode.Blazor.Components.AppParts.Loading;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Transfer;
using Codeer.LowCode.Blazor.Extras;
using Codeer.LowCode.Blazor.Extras.Services;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.RequestInterfaces;
using Codeer.LowCode.Blazor.Script;
using Codeer.LowCode.Blazor.Utils;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;

namespace Extras.Client.Shared.Services
{
    public interface IAppInfoServiceExtension : IAppInfoService
    {
        Guid Guid { get; set; }
        event EventHandler OnHotReload;
        Task InitializeAppAsync();
        void SetCurrentUserId(string id);
    }

    public class AppInfoService : IAppInfoServiceExtension
    {
        readonly NavigationManager _navigationManager;
        readonly IHttpService _http;
        readonly ScriptRuntimeTypeManager _scriptRuntimeTypeManager = new();
        readonly IToastService _toaster;
        readonly LoadingService _loadingService;
        HubConnection? _hubConnection;
        DesignData? _design;
        DateTime _lastHotReload = DateTime.Now;
        SystemConfigForFront? _config;
        LocalizeService? _localizeService;

        public ModuleData? CurrentUserData { get; private set; }

        public string CurrentUserId { get; private set; } = string.Empty;

        public Guid Guid { get; set; } = Guid.NewGuid();

        public event EventHandler OnHotReload = delegate { };

        public DesignData GetDesignData() => _design ?? new();

        public bool CanScriptDebug => _config?.CanScriptDebug == true;

        public string Localize(string text)
            => _localizeService?.Localize(text) ?? text;

        public AppInfoService(IHttpService http, LoadingService loadingService, NavigationManager navigationManager, ILogger logger, IToastService toaster)
        {
            _http = http;
            _navigationManager = navigationManager;
            _toaster = toaster;
            _loadingService = loadingService;
            _scriptRuntimeTypeManager.AddService(loadingService);
            _scriptRuntimeTypeManager.AddType<LoadingService.LoadingScope>();
            ExtrasClientInitializer.Initialize(this, http, logger, toaster);
        }
        public void SetCurrentUserId(string id) => CurrentUserId = id;

        public async Task InitializeAppAsync()
        {
            using var scope = _loadingService.StartLoading(int.MaxValue);

            await InitializeHotReloadAsync();
            if (_design != null) return;

            using var designDataStream = await _http.GetFromStreamAsync($"/api/module_data/design");
            _design = DesignDataTransferLogic.ToDesignData(designDataStream);
            _localizeService = await this.CreateLocalizeService();

            var currentUserModule = _design.Modules.Find(_design.AppSettings.CurrentUserModuleDesignName);
            if (currentUserModule == null || string.IsNullOrEmpty(CurrentUserId)) return;
            var currentUserRequest = new GetListRequest
            {
                Condition = new()
                {
                    ModuleName = currentUserModule.Name,
                    Condition = new FieldValueMatchCondition { SearchTargetVariable = "Id.Value", Comparison = MatchComparison.Equal, Value = MultiTypeValue.Create(CurrentUserId) }
                }
            };
            CurrentUserData = (await ModuleDataService.GetListAsync(_http, [currentUserRequest]))?.FirstOrDefault()?.Items.FirstOrDefault();
        }

        public ScriptRuntimeTypeManager GetScriptRuntimeTypeManager()
        => _scriptRuntimeTypeManager;

        public async Task<MemoryStream?> GetResourceAsync(string resourcePath)
        {
            var result = await _http.GetAsync($"/api/module_data/resource?resource={Uri.EscapeDataString(resourcePath)}", false);
            //無いファイルには、サーバーは種類 (Content-Type) の無い空の応答を返す
            if (result?.Content.Headers.ContentType == null) return null;
            return (MemoryStream)await result.Content.ReadAsStreamAsync();
        }

        public async Task<IReadOnlyList<string>?> GetResourcePathsAsync(string folder)
            => await _http.GetFromJsonAsync<List<string>>($"/api/module_data/resource_paths?folder={Uri.EscapeDataString(folder)}");

        public void ClearDesignData()
        {
            _toaster.Clear();
            Guid = Guid.NewGuid();
            _design = null;
            CurrentUserData = null;
            _scriptRuntimeTypeManager.ClearDesignCache();
        }

        async Task InitializeHotReloadAsync()
        {
            if (_config == null)
            {
                _config = await _http.GetFromJsonAsync<SystemConfigForFront>($"/api/module_data/config");
            }

            if (_config?.UseHotReload == true && _hubConnection == null)
            {
                _hubConnection = new HubConnectionBuilder()
                    .WithUrl(_navigationManager.ToAbsoluteUri("/hot_reload_hub"))
                    .Build();

                _hubConnection.On("ExecuteHotReload", async () =>
                {
                    //Adjustments as there are times when a single request comes multiple times.
                    var now = DateTime.Now;
                    if (now - _lastHotReload < TimeSpan.FromSeconds(3)) return;

                    _lastHotReload = now;

                    ClearDesignData();
                    await InitializeAppAsync();
                    OnHotReload?.Invoke(this, EventArgs.Empty);
                });
                await _hubConnection.StartAsync();
            }
        }
    }
}
