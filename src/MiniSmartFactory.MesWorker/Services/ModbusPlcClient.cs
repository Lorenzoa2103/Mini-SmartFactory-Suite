using System.Net;
using FluentModbus;
using Microsoft.Extensions.Options;
using MiniSmartFactory.Contracts.Modbus;
using MiniSmartFactory.Contracts.Models;
using MiniSmartFactory.MesWorker.Options;

namespace MiniSmartFactory.MesWorker.Services;

/// <summary>
/// Client Modbus TCP incapsulato usato dal MES Worker per interrogare PRESSA_01 e FORNO_01.
/// </summary>
public sealed class ModbusPlcClient : IDisposable
{
    private readonly MesWorkerOptions _options;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private ModbusTcpClient? _client;

    public ModbusPlcClient(IOptions<MesWorkerOptions> options)
    {
        _options = options.Value;
    }

    public bool IsConnected => _client is { IsConnected: true };

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            if (_client is { IsConnected: true })
            {
                return;
            }

            DisconnectInternal();

            var client = new ModbusTcpClient
            {
                ReadTimeout = 2000,
                WriteTimeout = 2000
            };

            var endpoint = new IPEndPoint(IPAddress.Parse(_options.PlcHost), _options.PlcPort);
            await Task.Run(() => client.Connect(endpoint), cancellationToken);
            _client = client;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<PlcMachineSnapshot> ReadMachineSnapshotAsync(
        string machineCode,
        byte unitId,
        CancellationToken cancellationToken)
    {
        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            if (_client is null || !_client.IsConnected)
            {
                throw new InvalidOperationException("Client Modbus non connesso al PLC.");
            }

            return await Task.Run(() =>
            {
                short[] registers = _client
                    .ReadHoldingRegisters<short>(unitId, 0, ModbusMap.HoldingRegisterCount)
                    .ToArray();

                byte[] coils = _client
                    .ReadCoils(unitId, 0, ModbusMap.CoilCount)
                    .ToArray();

                short rawState = registers[ModbusMap.StateRegister];
                if (rawState < 0 || rawState > 2)
                {
                    throw new InvalidDataException(
                        $"Stato macchina Modbus non valido ({rawState}) letto da {machineCode} (Unit {unitId}).");
                }

                var state = (MachineState)(byte)rawState;
                ushort goodCounter = unchecked((ushort)registers[ModbusMap.GoodPartsRegister]);
                ushort scrapCounter = unchecked((ushort)registers[ModbusMap.ScrapPartsRegister]);
                decimal temperature = ModbusMap.FromRawTemperatureX10(registers[ModbusMap.TemperatureX10Register]);
                decimal setpoint = ModbusMap.FromRawTemperatureX10(registers[ModbusMap.SetpointX10Register]);
                var alarmCode = (PlcAlarmCode)unchecked((ushort)registers[ModbusMap.AlarmCodeRegister]);

                bool isRunningCoil = (coils[0] & (1 << ModbusMap.IsRunningCoil)) != 0;
                bool hasAlarmCoil = (coils[0] & (1 << ModbusMap.HasAlarmCoil)) != 0;
                bool overTempCoil = (coils[0] & (1 << ModbusMap.OverTemperatureCoil)) != 0;

                return new PlcMachineSnapshot(
                    MachineCode: machineCode,
                    UnitId: unitId,
                    State: state,
                    GoodPartsCounter: goodCounter,
                    ScrapPartsCounter: scrapCounter,
                    TemperatureCelsius: temperature,
                    SetpointCelsius: setpoint,
                    AlarmCode: alarmCode,
                    IsRunningCoil: isRunningCoil,
                    HasAlarmCoil: hasAlarmCoil,
                    OverTemperatureCoil: overTempCoil,
                    TimestampUtc: DateTime.UtcNow);
            }, cancellationToken);
        }
        catch
        {
            // In caso di errore socket/protocollo forziamo la chiusura per ripartire puliti al prossimo reconnect.
            DisconnectInternal();
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public void Disconnect()
    {
        _ioLock.Wait();
        try
        {
            DisconnectInternal();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private void DisconnectInternal()
    {
        if (_client is null)
        {
            return;
        }

        try
        {
            if (_client.IsConnected)
            {
                _client.Disconnect();
            }
        }
        catch
        {
            // Ignora errori durante la chiusura di un socket già caduto
        }
        finally
        {
            _client.Dispose();
            _client = null;
        }
    }

    public void Dispose()
    {
        Disconnect();
        _ioLock.Dispose();
    }
}

