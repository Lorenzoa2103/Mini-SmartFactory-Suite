using System.Net;
using FluentModbus;
using MiniSmartFactory.Contracts;
using MiniSmartFactory.Contracts.Modbus;
using MiniSmartFactory.Contracts.Models;

namespace MiniSmartFactory.PlcSimulator;

/// <summary>
/// Server Modbus TCP locale che espone PRESSA_01 (Unit 1) e FORNO_01 (Unit 2) sulla porta configurata.
/// </summary>
public sealed class PlcModbusServer : IDisposable
{
    private readonly string _ipAddress;
    private readonly int _port;
    private readonly ModbusTcpServer _server;
    private readonly List<SimulatedMachine> _machines;
    private readonly object _commandSync = new();
    private readonly Queue<(byte UnitId, PlcCommand Command)> _localCommands = new();

    public PlcModbusServer(string ipAddress = SuiteDefaults.DefaultPlcHost, int port = SuiteDefaults.DefaultPlcPort)
    {
        _ipAddress = ipAddress;
        _port = port;
        _server = new ModbusTcpServer();

        _machines =
        [
            new SimulatedMachine(
                machineCode: SuiteDefaults.PressMachineCode,
                unitId: ModbusMap.PressUnitId,
                initialSetpoint: 65.0m,
                cycleTimeSeconds: 2.0,
                initialState: MachineState.Run),
            new SimulatedMachine(
                machineCode: SuiteDefaults.OvenMachineCode,
                unitId: ModbusMap.OvenUnitId,
                initialSetpoint: 185.0m,
                cycleTimeSeconds: 3.0,
                initialState: MachineState.Run)
        ];

        foreach (var machine in _machines)
        {
            _server.AddUnit(machine.UnitId);
        }
    }

    public void EnqueueLocalCommand(byte unitId, PlcCommand command)
    {
        lock (_commandSync)
        {
            _localCommands.Enqueue((unitId, command));
        }
    }

    public IReadOnlyList<PlcMachineSnapshot> GetSnapshots()
    {
        lock (_server.Lock)
        {
            return _machines.Select(m => m.CreateSnapshot()).ToList();
        }
    }

    /// <summary>
    /// Avvia il server Modbus TCP e aggiorna ciclicamente registri e coil fino alla cancellazione.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken, Action<string>? onEventLog = null)
    {
        // Inizializza subito i registri prima di aprire la porta TCP così nessun client legge zeri spuri
        WriteAllMachinesToModbusRegisters(initializeSetpoint: true);

        _server.Start(new IPEndPoint(IPAddress.Parse(_ipAddress), _port));
        onEventLog?.Invoke($"Server Modbus TCP in ascolto su {_ipAddress}:{_port} (Unit 1 = {SuiteDefaults.PressMachineCode}, Unit 2 = {SuiteDefaults.OvenMachineCode}).");

        const int tickMilliseconds = 250;
        const double tickSeconds = tickMilliseconds / 1000.0;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ProcessTick(tickSeconds, onEventLog);
                await Task.Delay(tickMilliseconds, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            onEventLog?.Invoke("Richiesta di arresto ricevuta: chiusura ordinata del simulatore PLC...");
        }
        finally
        {
            _server.Stop();
            onEventLog?.Invoke("Server Modbus TCP arrestato.");
        }
    }

    private void ProcessTick(double deltaSeconds, Action<string>? onEventLog)
    {
        // 1. Preleva eventuali comandi locali arrivati dalla tastiera della console
        List<(byte UnitId, PlcCommand Command)> pendingLocal = [];
        lock (_commandSync)
        {
            while (_localCommands.Count > 0)
            {
                pendingLocal.Add(_localCommands.Dequeue());
            }
        }

        // 2. Sincronizza in modo atomico con la memoria Modbus (lock richiesto da FluentModbus)
        lock (_server.Lock)
        {
            foreach (var machine in _machines)
            {
                var registers = _server.GetHoldingRegisters(machine.UnitId);

                // Legge eventuale cambio setpoint scritto da un client Modbus
                short rawSetpoint = registers[ModbusMap.SetpointX10Register];
                machine.ApplySetpointFromRegister(rawSetpoint);

                // Legge ed esegue eventuale comando scritto dal client Modbus nel registro CommandRegister
                ushort rawCommand = unchecked((ushort)registers[ModbusMap.CommandRegister]);
                if (rawCommand != (ushort)PlcCommand.None)
                {
                    var command = (PlcCommand)rawCommand;
                    string? msg = machine.ApplyCommand(command);
                    if (msg is not null)
                    {
                        onEventLog?.Invoke($"[MODBUS CMD] {msg}");
                    }

                    // Azzera il registro comando dopo averlo consumato
                    registers[ModbusMap.CommandRegister] = 0;
                }

                // Esegue eventuali comandi locali dalla console
                foreach (var local in pendingLocal.Where(c => c.UnitId == machine.UnitId))
                {
                    string? msg = machine.ApplyCommand(local.Command);
                    if (msg is not null)
                    {
                        onEventLog?.Invoke($"[LOCAL CMD]  {msg}");
                    }
                }

                // Avanza la fisica della macchina
                machine.Step(deltaSeconds);

                // Pubblica stato, contatori, temperatura, allarme, setpoint e coil nei banchi Modbus
                WriteMachineToModbus(machine, registers, _server.GetCoils(machine.UnitId));
            }
        }
    }

    private void WriteAllMachinesToModbusRegisters(bool initializeSetpoint)
    {
        lock (_server.Lock)
        {
            foreach (var machine in _machines)
            {
                var registers = _server.GetHoldingRegisters(machine.UnitId);
                if (initializeSetpoint)
                {
                    registers[ModbusMap.SetpointX10Register] = ModbusMap.ToRawTemperatureX10(machine.SetpointCelsius);
                    registers[ModbusMap.CommandRegister] = 0;
                }

                WriteMachineToModbus(machine, registers, _server.GetCoils(machine.UnitId));
            }
        }
    }

    private static void WriteMachineToModbus(SimulatedMachine machine, Span<short> registers, Span<byte> coils)
    {
        registers[ModbusMap.StateRegister] = (short)machine.State;
        registers[ModbusMap.GoodPartsRegister] = unchecked((short)machine.GoodPartsCounter);
        registers[ModbusMap.ScrapPartsRegister] = unchecked((short)machine.ScrapPartsCounter);
        registers[ModbusMap.TemperatureX10Register] = ModbusMap.ToRawTemperatureX10(machine.TemperatureCelsius);
        registers[ModbusMap.AlarmCodeRegister] = unchecked((short)(ushort)machine.AlarmCode);
        registers[ModbusMap.SetpointX10Register] = ModbusMap.ToRawTemperatureX10(machine.SetpointCelsius);

        // Le Coil sono impacchettate a bit dentro byte: aggiorniamo solo i bit 0, 1 e 2.
        byte mask = 0b1111_1000;
        byte value = (byte)(
            (coils[0] & mask)
            | (machine.State == MachineState.Run ? (1 << ModbusMap.IsRunningCoil) : 0)
            | (machine.State == MachineState.Alarm ? (1 << ModbusMap.HasAlarmCoil) : 0)
            | (machine.IsOverTemperature ? (1 << ModbusMap.OverTemperatureCoil) : 0));

        coils[0] = value;
    }

    public void Dispose()
    {
        _server.Dispose();
    }
}

