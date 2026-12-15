using System.Windows;
using Microsoft.Extensions.Configuration;
using MiniSmartFactory.Contracts;
using MiniSmartFactory.Data;
using MiniSmartFactory.Data.Interfaces;
using MiniSmartFactory.Data.Repositories;
using MiniSmartFactory.HmiWpf.Services;
using MiniSmartFactory.HmiWpf.ViewModels;

namespace MiniSmartFactory.HmiWpf;

/// <summary>
/// Code-behind minimale della finestra principale: carica configurazione, collega orchestratore
/// e servizi al MainViewModel e gestisce la chiusura ordinata.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();

        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
            .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false)
            .AddUserSecrets<MainWindow>(optional: true)
            .AddEnvironmentVariables()
            .Build();

        string plcHost = configuration["Hmi:PlcHost"] ?? SuiteDefaults.DefaultPlcHost;
        int plcPort = int.TryParse(configuration["Hmi:PlcPort"], out int p) ? p : SuiteDefaults.DefaultPlcPort;
        int plcPollingMs = int.TryParse(configuration["Hmi:PlcPollingMs"], out int pollMs) ? pollMs : 1000;
        int sqlRefreshSeconds = int.TryParse(configuration["Hmi:SqlRefreshSeconds"], out int sqlSec) ? sqlSec : 3;
        int oeeWindowMinutes = int.TryParse(configuration["Hmi:OeeWindowMinutes"], out int oeeMin) ? oeeMin : 10;
        int mesPollingSec = int.TryParse(configuration["Hmi:MesPollingIntervalSeconds"], out int mesSec) ? mesSec : 2;
        string erpBaseUrl = configuration["Hmi:ErpBaseUrl"] ?? "http://localhost:5055";
        string n8nBaseUrl = configuration["Hmi:N8nBaseUrl"] ?? "http://localhost:5678";
        bool autoStartServices = !bool.TryParse(configuration["Hmi:AutoStartBackendServices"], out bool auto) || auto;

        int erpPort = Uri.TryCreate(erpBaseUrl, UriKind.Absolute, out var erpUri) ? erpUri.Port : 5055;

        string? connectionString = configuration.GetConnectionString(DatabaseDefaults.ConnectionStringName);
        IFactoryRepository? repository = !string.IsNullOrWhiteSpace(connectionString)
            ? new SqlFactoryRepository(new SqlConnectionFactory(connectionString))
            : null;

        var modbusService = new HmiModbusService(plcHost, plcPort);
        var healthService = new ExternalHealthService(erpBaseUrl, n8nBaseUrl);

        MainViewModel? vmRef = null;
        var orchestrator = new BackgroundServicesOrchestrator(
            plcHost,
            plcPort,
            erpPort,
            onLog: line => vmRef?.AppendServiceLog(line));

        bool ConfirmDatabaseReset()
        {
            var answer = MessageBox.Show(
                this,
                "Vuoi davvero svuotare LogProduzione, Allarmi, NotificheOutbox e OrdiniProduzione in MiniSmartFactoryDB e ripristinare i 2 ordini demo iniziali?",
                "Conferma Reset Database Demo",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            return answer == MessageBoxResult.Yes;
        }

        _viewModel = new MainViewModel(
            modbusService,
            repository,
            orchestrator,
            healthService,
            ConfirmDatabaseReset,
            plcPollingMs,
            sqlRefreshSeconds,
            oeeWindowMinutes,
            mesPollingSec,
            autoStartServices);

        vmRef = _viewModel;
        DataContext = _viewModel;
        Loaded += (_, _) => _viewModel.StartAll();
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.ShutdownOnWindowClosed();
        _viewModel.Dispose();
        base.OnClosed(e);
    }
}
