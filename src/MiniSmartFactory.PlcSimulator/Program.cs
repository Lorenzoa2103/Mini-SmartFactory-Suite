using System.Net;
using FluentModbus;
using MiniSmartFactory.Contracts;
using MiniSmartFactory.Contracts.Modbus;
using MiniSmartFactory.Contracts.Models;
using MiniSmartFactory.PlcSimulator;

// ============================================================================
// MiniSmartFactory.PlcSimulator — Simulatore PLC Modbus TCP (Fase 2)
// Espone PRESSA_01 (Unit 1) e FORNO_01 (Unit 2) su 127.0.0.1:5020.
// Usa --self-test per eseguire un collaudo automatico client/server Modbus TCP.
// ============================================================================

if (args.Contains("--self-test", StringComparer.OrdinalIgnoreCase))
{
    int exitCode = await RunModbusSelfTestAsync();
    Environment.ExitCode = exitCode;
    return;
}

Console.WriteLine($"=== {SuiteDefaults.SuiteName} — Simulatore PLC Modbus TCP ===");
Console.WriteLine("Comandi rapidi da tastiera:");
Console.WriteLine("  [1] PRESSA_01 START   | [2] PRESSA_01 STOP   | [A] PRESSA_01 Allarme Test");
Console.WriteLine("  [3] FORNO_01  START   | [4] FORNO_01  STOP   | [R] Reset Allarmi (entrambe)");
Console.WriteLine("  [C] Azzera Contatori  | [Q] o Ctrl+C per arrestare pulitamente");
Console.WriteLine();

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

using var plcServer = new PlcModbusServer(SuiteDefaults.DefaultPlcHost, SuiteDefaults.DefaultPlcPort);

Task serverTask = plcServer.RunAsync(
    cts.Token,
    onEventLog: message => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {message}"));

// Task che stampa periodicamente una tabella riassuntiva dello stato delle 2 macchine
Task telemetryTask = PrintTelemetryLoopAsync(plcServer, cts.Token);

// Ascolto comandi rapidi da tastiera solo se la console è interattiva
Task? keyboardTask = !Console.IsInputRedirected
    ? ListenKeyboardLoopAsync(plcServer, cts)
    : null;

await serverTask;
await telemetryTask;
if (keyboardTask is not null)
{
    await keyboardTask;
}

static async Task PrintTelemetryLoopAsync(PlcModbusServer plcServer, CancellationToken cancellationToken)
{
    try
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            var snapshots = plcServer.GetSnapshots();
            foreach (var s in snapshots)
            {
                Console.WriteLine(
                    $"[{DateTime.Now:HH:mm:ss}] {s.MachineCode,-9} (U{s.UnitId}) | Stato: {s.State,-5} | " +
                    $"Buoni: {s.GoodPartsCounter,4} | Scarti: {s.ScrapPartsCounter,3} | " +
                    $"Temp: {s.TemperatureCelsius,5:F1}°C (SP: {s.SetpointCelsius:F1}°C) | Allarme: {s.AlarmCode}");
            }
        }
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        // Arresto pulito atteso
    }
}

static Task ListenKeyboardLoopAsync(PlcModbusServer plcServer, CancellationTokenSource cts) =>
    Task.Run(() =>
    {
        while (!cts.IsCancellationRequested)
        {
            if (!Console.KeyAvailable)
            {
                Thread.Sleep(100);
                continue;
            }

            var key = Console.ReadKey(intercept: true).Key;
            switch (key)
            {
                case ConsoleKey.D1:
                case ConsoleKey.NumPad1:
                    plcServer.EnqueueLocalCommand(ModbusMap.PressUnitId, PlcCommand.Start);
                    break;
                case ConsoleKey.D2:
                case ConsoleKey.NumPad2:
                    plcServer.EnqueueLocalCommand(ModbusMap.PressUnitId, PlcCommand.Stop);
                    break;
                case ConsoleKey.D3:
                case ConsoleKey.NumPad3:
                    plcServer.EnqueueLocalCommand(ModbusMap.OvenUnitId, PlcCommand.Start);
                    break;
                case ConsoleKey.D4:
                case ConsoleKey.NumPad4:
                    plcServer.EnqueueLocalCommand(ModbusMap.OvenUnitId, PlcCommand.Stop);
                    break;
                case ConsoleKey.A:
                    plcServer.EnqueueLocalCommand(ModbusMap.PressUnitId, PlcCommand.TriggerTestAlarm);
                    break;
                case ConsoleKey.R:
                    plcServer.EnqueueLocalCommand(ModbusMap.PressUnitId, PlcCommand.ResetAlarm);
                    plcServer.EnqueueLocalCommand(ModbusMap.OvenUnitId, PlcCommand.ResetAlarm);
                    break;
                case ConsoleKey.C:
                    plcServer.EnqueueLocalCommand(ModbusMap.PressUnitId, PlcCommand.ResetCounters);
                    plcServer.EnqueueLocalCommand(ModbusMap.OvenUnitId, PlcCommand.ResetCounters);
                    break;
                case ConsoleKey.Q:
                    cts.Cancel();
                    break;
            }
        }
    });

// ============================================================================
// Self-test automatico end-to-end del protocollo Modbus TCP locale (Fase 2)
// Verifica realmente che il PLC risponda e cambi stato ai comandi ricevuti.
// ============================================================================
static async Task<int> RunModbusSelfTestAsync()
{
    Console.WriteLine($"=== {SuiteDefaults.SuiteName} — Self-Test Modbus TCP ({SuiteDefaults.DefaultPlcHost}:{SuiteDefaults.DefaultPlcPort}) ===");

    using var cts = new CancellationTokenSource();
    using var plcServer = new PlcModbusServer(SuiteDefaults.DefaultPlcHost, SuiteDefaults.DefaultPlcPort);

    Task serverTask = plcServer.RunAsync(cts.Token, msg => Console.WriteLine($"  [PLC] {msg}"));

    try
    {
        // Attende brevemente che il socket di ascolto sia pronto
        await Task.Delay(350);

        using var client = new ModbusTcpClient();
        client.Connect(new IPEndPoint(IPAddress.Parse(SuiteDefaults.DefaultPlcHost), SuiteDefaults.DefaultPlcPort));

        // 1. Verifica lettura iniziale di entrambe le unità (PRESSA_01 e FORNO_01)
        var pressInit = ReadUnit(client, ModbusMap.PressUnitId);
        var ovenInit = ReadUnit(client, ModbusMap.OvenUnitId);
        Console.WriteLine($"  [TEST 1] Lettura iniziale PRESSA_01: Stato={pressInit.State}, Temp={pressInit.Temp:F1}°C, SP={pressInit.Setpoint:F1}°C");
        Console.WriteLine($"  [TEST 1] Lettura iniziale FORNO_01 : Stato={ovenInit.State}, Temp={ovenInit.Temp:F1}°C, SP={ovenInit.Setpoint:F1}°C");

        AssertTrue(pressInit.State == MachineState.Run, "PRESSA_01 doveva partire in RUN");
        AssertTrue(ovenInit.State == MachineState.Run, "FORNO_01 doveva partire in RUN");
        AssertTrue(pressInit.Setpoint == 65.0m, "Setpoint iniziale PRESSA_01 doveva essere 65.0°C");
        AssertTrue(ovenInit.Setpoint == 185.0m, "Setpoint iniziale FORNO_01 doveva essere 185.0°C");

        // 2. Comando STOP via Modbus TCP su PRESSA_01 e verifica stato letto dal PLC
        client.WriteSingleRegister(ModbusMap.PressUnitId, ModbusMap.CommandRegister, (short)PlcCommand.Stop);
        await Task.Delay(400);
        var pressStopped = ReadUnit(client, ModbusMap.PressUnitId);
        Console.WriteLine($"  [TEST 2] Dopo STOP su PRESSA_01: Stato={pressStopped.State}, IsRunningCoil={pressStopped.IsRunning}, CmdReg={pressStopped.CommandReg}");
        AssertTrue(pressStopped.State == MachineState.Stop, "PRESSA_01 doveva passare a STOP");
        AssertTrue(!pressStopped.IsRunning, "IsRunningCoil doveva essere false in STOP");
        AssertTrue(pressStopped.CommandReg == 0, "CommandRegister doveva tornare a 0 dopo l'esecuzione");

        // 3. Comando TRIGGER_TEST_ALARM su FORNO_01 -> verifica ALARM + HasAlarmCoil
        client.WriteSingleRegister(ModbusMap.OvenUnitId, ModbusMap.CommandRegister, (short)PlcCommand.TriggerTestAlarm);
        await Task.Delay(400);
        var ovenAlarm = ReadUnit(client, ModbusMap.OvenUnitId);
        Console.WriteLine($"  [TEST 3] Dopo TRIGGER_TEST_ALARM su FORNO_01: Stato={ovenAlarm.State}, AlarmCode={ovenAlarm.AlarmCode}, HasAlarmCoil={ovenAlarm.HasAlarm}");
        AssertTrue(ovenAlarm.State == MachineState.Alarm, "FORNO_01 doveva entrare in ALARM");
        AssertTrue(ovenAlarm.AlarmCode == PlcAlarmCode.ManualTestAlarm, "AlarmCode doveva essere ManualTestAlarm (102)");
        AssertTrue(ovenAlarm.HasAlarm, "HasAlarmCoil doveva essere true");

        // 4. Verifica che START venga rifiutato finché l'allarme è attivo
        client.WriteSingleRegister(ModbusMap.OvenUnitId, ModbusMap.CommandRegister, (short)PlcCommand.Start);
        await Task.Delay(400);
        var ovenStillAlarm = ReadUnit(client, ModbusMap.OvenUnitId);
        AssertTrue(ovenStillAlarm.State == MachineState.Alarm, "START durante ALARM doveva essere rifiutato dal PLC");

        // 5. Comando RESET_ALARM -> torna in STOP senza allarme, poi START -> torna in RUN
        client.WriteSingleRegister(ModbusMap.OvenUnitId, ModbusMap.CommandRegister, (short)PlcCommand.ResetAlarm);
        await Task.Delay(400);
        var ovenReset = ReadUnit(client, ModbusMap.OvenUnitId);
        Console.WriteLine($"  [TEST 4] Dopo RESET_ALARM su FORNO_01: Stato={ovenReset.State}, AlarmCode={ovenReset.AlarmCode}");
        AssertTrue(ovenReset.State == MachineState.Stop && ovenReset.AlarmCode == PlcAlarmCode.None, "RESET_ALARM doveva riportare FORNO_01 in STOP senza allarme");

        client.WriteSingleRegister(ModbusMap.OvenUnitId, ModbusMap.CommandRegister, (short)PlcCommand.Start);
        await Task.Delay(400);
        var ovenRestarted = ReadUnit(client, ModbusMap.OvenUnitId);
        AssertTrue(ovenRestarted.State == MachineState.Run, "START dopo RESET_ALARM doveva riportare FORNO_01 in RUN");

        // 6. Modifica Setpoint su PRESSA_01 via Modbus TCP (es. 72.5°C -> 725)
        client.WriteSingleRegister(ModbusMap.PressUnitId, ModbusMap.SetpointX10Register, ModbusMap.ToRawTemperatureX10(72.5m));
        await Task.Delay(400);
        var pressNewSp = ReadUnit(client, ModbusMap.PressUnitId);
        Console.WriteLine($"  [TEST 5] Dopo cambio Setpoint PRESSA_01: SP={pressNewSp.Setpoint:F1}°C");
        AssertTrue(pressNewSp.Setpoint == 72.5m, "Setpoint PRESSA_01 doveva aggiornarsi a 72.5°C");

        client.Disconnect();
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n[OK] Tutti i 5 test Modbus TCP (lettura, comandi, sicurezza allarme, setpoint) sono SUPERATI!");
        Console.ResetColor();
        return 0;
    }
    catch (Exception ex)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"\n[FAIL] Self-test Modbus fallito: {ex.Message}");
        Console.ResetColor();
        return 1;
    }
    finally
    {
        cts.Cancel();
        await serverTask;
    }
}

static (MachineState State, ushort Good, ushort Scrap, decimal Temp, PlcAlarmCode AlarmCode, decimal Setpoint, ushort CommandReg, bool IsRunning, bool HasAlarm)
    ReadUnit(ModbusTcpClient client, byte unitId)
{
    short[] regs = client.ReadHoldingRegisters<short>(unitId, 0, ModbusMap.HoldingRegisterCount).ToArray();
    byte[] coils = client.ReadCoils(unitId, 0, ModbusMap.CoilCount).ToArray();

    return (
        State: (MachineState)regs[ModbusMap.StateRegister],
        Good: unchecked((ushort)regs[ModbusMap.GoodPartsRegister]),
        Scrap: unchecked((ushort)regs[ModbusMap.ScrapPartsRegister]),
        Temp: ModbusMap.FromRawTemperatureX10(regs[ModbusMap.TemperatureX10Register]),
        AlarmCode: (PlcAlarmCode)unchecked((ushort)regs[ModbusMap.AlarmCodeRegister]),
        Setpoint: ModbusMap.FromRawTemperatureX10(regs[ModbusMap.SetpointX10Register]),
        CommandReg: unchecked((ushort)regs[ModbusMap.CommandRegister]),
        IsRunning: (coils[0] & (1 << ModbusMap.IsRunningCoil)) != 0,
        HasAlarm: (coils[0] & (1 << ModbusMap.HasAlarmCoil)) != 0);
}

static void AssertTrue(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}
