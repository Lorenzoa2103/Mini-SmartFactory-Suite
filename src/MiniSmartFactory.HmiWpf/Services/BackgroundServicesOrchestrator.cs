using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace MiniSmartFactory.HmiWpf.Services;

public enum ManagedServiceKind
{
    Plc,
    Erp,
    Worker
}

/// <summary>
/// Avvia e gestisce in background (senza finestre console visibili) i 3 servizi veri della suite:
/// MiniSmartFactory.PlcSimulator, MiniSmartFactory.ErpApi e MiniSmartFactory.MesWorker.
/// Funziona sia dalla cartella pubblicata (services\...) sia in sviluppo da Visual Studio (src\...\bin\...).
/// </summary>
public sealed class BackgroundServicesOrchestrator : IDisposable
{
    private readonly string _plcHost;
    private readonly int _plcPort;
    private readonly int _erpPort;
    private readonly Action<string> _onLog;
    private readonly object _sync = new();
    private readonly Dictionary<ManagedServiceKind, Process> _managedProcesses = new();

    public BackgroundServicesOrchestrator(
        string plcHost,
        int plcPort,
        int erpPort,
        Action<string> onLog)
    {
        _plcHost = plcHost;
        _plcPort = plcPort;
        _erpPort = erpPort;
        _onLog = onLog;
    }

    public bool IsRunning(ManagedServiceKind kind)
    {
        lock (_sync)
        {
            if (_managedProcesses.TryGetValue(kind, out var proc) && !proc.HasExited)
            {
                return true;
            }
        }

        string processName = GetProcessName(kind);
        return Process.GetProcessesByName(processName).Length > 0;
    }

    public void StartAllIfNeeded()
    {
        StartService(ManagedServiceKind.Plc);
        StartService(ManagedServiceKind.Erp);
        StartService(ManagedServiceKind.Worker);
    }

    public bool StartService(ManagedServiceKind kind)
    {
        string label = GetLabel(kind);

        if (IsAlreadyActive(kind))
        {
            _onLog($"[{label}] Già attivo esternamente o in background: riutilizzo l'istanza esistente.");
            return true;
        }

        string? exePath = ResolveExecutablePath(kind);
        if (exePath is null)
        {
            _onLog($"[{label}] Eseguibile non trovato. Compila la soluzione o usa scripts/publish-suite.ps1.");
            return false;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                _onLog($"[{label}] {e.Data}");
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                _onLog($"[{label} ERR] {e.Data}");
            }
        };

        process.Exited += (_, _) =>
        {
            _onLog($"[{label}] Processo terminato (exit code {SafeExitCode(process)}).");
        };

        try
        {
            if (!process.Start())
            {
                _onLog($"[{label}] Impossibile avviare {exePath}.");
                process.Dispose();
                return false;
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            lock (_sync)
            {
                _managedProcesses[kind] = process;
            }

            _onLog($"[{label}] Avviato in background (PID {process.Id}) da {exePath}.");
            return true;
        }
        catch (Exception ex)
        {
            _onLog($"[{label}] Errore avvio: {ex.Message}");
            process.Dispose();
            return false;
        }
    }

    public bool StopService(ManagedServiceKind kind)
    {
        string label = GetLabel(kind);
        bool stoppedAny = false;

        lock (_sync)
        {
            if (_managedProcesses.TryGetValue(kind, out var managed))
            {
                try
                {
                    if (!managed.HasExited)
                    {
                        managed.Kill(entireProcessTree: true);
                        managed.WaitForExit(2000);
                        stoppedAny = true;
                    }
                }
                catch
                {
                    // Ignora se già terminato
                }
                finally
                {
                    managed.Dispose();
                    _managedProcesses.Remove(kind);
                }
            }
        }

        // Se l'operatore ha premuto esplicitamente Stop, termina eventuali altre istanze locali dello stesso exe
        foreach (var proc in Process.GetProcessesByName(GetProcessName(kind)))
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(1500);
                    stoppedAny = true;
                }
            }
            catch
            {
                // Ignora processi non terminabili
            }
            finally
            {
                proc.Dispose();
            }
        }

        _onLog(stoppedAny
            ? $"[{label}] Arrestato su richiesta dal pannello Testing."
            : $"[{label}] Non risultava in esecuzione.");

        return stoppedAny;
    }

    /// <summary>
    /// Ferma SOLO i processi avviati da questo orchestratore (chiamato alla chiusura della HMI se non si vogliono mantenere attivi).
    /// </summary>
    public void StopManagedServicesOnly()
    {
        List<(ManagedServiceKind Kind, Process Proc)> snapshot;
        lock (_sync)
        {
            snapshot = _managedProcesses.Select(kv => (kv.Key, kv.Value)).ToList();
            _managedProcesses.Clear();
        }

        foreach (var (kind, proc) in snapshot)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(1500);
                }
            }
            catch
            {
                // Ignora errori in chiusura
            }
            finally
            {
                proc.Dispose();
                _onLog($"[{GetLabel(kind)}] Chiuso con la HMI.");
            }
        }
    }

    private bool IsAlreadyActive(ManagedServiceKind kind)
    {
        if (IsRunning(kind))
        {
            return true;
        }

        return kind switch
        {
            ManagedServiceKind.Plc => IsTcpPortOpen(_plcHost, _plcPort),
            ManagedServiceKind.Erp => IsTcpPortOpen("127.0.0.1", _erpPort),
            _ => false
        };
    }

    private static bool IsTcpPortOpen(string host, int port)
    {
        try
        {
            using var tcp = new TcpClient();
            var task = tcp.ConnectAsync(host, port);
            return task.Wait(TimeSpan.FromMilliseconds(200)) && tcp.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolveExecutablePath(ManagedServiceKind kind)
    {
        string projectName = GetProcessName(kind);
        string folderName = kind switch
        {
            ManagedServiceKind.Plc => "PlcSimulator",
            ManagedServiceKind.Erp => "ErpApi",
            ManagedServiceKind.Worker => "MesWorker",
            _ => projectName
        };

        string exeName = $"{projectName}.exe";
        string baseDir = AppContext.BaseDirectory;

        // 1. Layout pubblicato all-in-one: <CartellaHmi>\services\<Service>\<Project>.exe
        string publishedCandidate = Path.Combine(baseDir, "services", folderName, exeName);
        if (File.Exists(publishedCandidate))
        {
            return publishedCandidate;
        }

        // 2. Fallback: stessa cartella della HMI
        string siblingCandidate = Path.Combine(baseDir, exeName);
        if (File.Exists(siblingCandidate))
        {
            return siblingCandidate;
        }

        // 3. Layout di sviluppo Visual Studio: risale fino alla cartella src\
        var dir = new DirectoryInfo(baseDir);
        while (dir is not null)
        {
            string srcCandidate = string.Equals(dir.Name, "src", StringComparison.OrdinalIgnoreCase)
                ? dir.FullName
                : Path.Combine(dir.FullName, "src");

            if (Directory.Exists(srcCandidate))
            {
                string[] configs = ["Debug", "Release"];
                foreach (string config in configs)
                {
                    string devExe = Path.Combine(srcCandidate, projectName, "bin", config, "net10.0", exeName);
                    if (File.Exists(devExe))
                    {
                        return devExe;
                    }
                }
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static string GetProcessName(ManagedServiceKind kind) => kind switch
    {
        ManagedServiceKind.Plc => "MiniSmartFactory.PlcSimulator",
        ManagedServiceKind.Erp => "MiniSmartFactory.ErpApi",
        ManagedServiceKind.Worker => "MiniSmartFactory.MesWorker",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string GetLabel(ManagedServiceKind kind) => kind switch
    {
        ManagedServiceKind.Plc => "PLC",
        ManagedServiceKind.Erp => "ERP",
        ManagedServiceKind.Worker => "MES",
        _ => "SVC"
    };

    private static int SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch
        {
            return -1;
        }
    }

    public void Dispose()
    {
        // Nota: StopManagedServicesOnly viene chiamato esplicitamente da MainWindow in base alla scelta utente
        lock (_sync)
        {
            foreach (var proc in _managedProcesses.Values)
            {
                proc.Dispose();
            }

            _managedProcesses.Clear();
        }
    }
}

