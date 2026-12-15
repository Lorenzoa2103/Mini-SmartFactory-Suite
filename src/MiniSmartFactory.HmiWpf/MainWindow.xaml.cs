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
/// Code-behind minimale della finestra principale: assembla configurazione, servizi e ViewModel (MVVM).
/// Tutta la logica di presentazione, polling e comandi vive in MainViewModel.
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
        int sqlRefreshSeconds = int.TryParse(configuration["Hmi:SqlRefreshSeconds"], out int sqlSec) ? sqlSec : 4;
        int oeeWindowMinutes = int.TryParse(configuration["Hmi:OeeWindowMinutes"], out int oeeMin) ? oeeMin : 10;
        int mesPollingSec = int.TryParse(configuration["Hmi:MesPollingIntervalSeconds"], out int mesSec) ? mesSec : 2;

        string? connectionString = configuration.GetConnectionString(DatabaseDefaults.ConnectionStringName);
        IFactoryRepository? repository = !string.IsNullOrWhiteSpace(connectionString)
            ? new SqlFactoryRepository(new SqlConnectionFactory(connectionString))
            : null;

        var modbusService = new HmiModbusService(plcHost, plcPort);

        _viewModel = new MainViewModel(
            modbusService,
            repository,
            plcPollingMs,
            sqlRefreshSeconds,
            oeeWindowMinutes,
            mesPollingSec);

        DataContext = _viewModel;
        Loaded += (_, _) => _viewModel.StartLoops();
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.Dispose();
        base.OnClosed(e);
    }
}
