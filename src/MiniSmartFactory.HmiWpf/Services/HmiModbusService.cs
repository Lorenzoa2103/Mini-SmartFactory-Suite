using System.IO;
using System.Net;
using FluentModbus;
using MiniSmartFactory.Contracts.Modbus;
using MiniSmartFactory.Contracts.Models;

namespace MiniSmartFactory.HmiWpf.Services;

/// <summary>
/// Servizio Modbus TCP dedicato alla HMI WPF: gestisce letture live e invio comandi/setpoint
/// su thread di background con sincronizzazione (SemaphoreSlim) per mantenere reattivo il UI thread.
/// </summary>
public sealed class HmiModbusService : IDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private ModbusTcpClient? _client;

    public HmiModbusService(string host, int port)
    {
        _host = host;
        _port = port;
    }

    public async Task<PlcMachineSnapshot> ReadMachineAsync(
        string machineCode,
        byte unitId,
        CancellationToken cancellationToken)
    {
        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                var client = EnsureConnectedInternal();

                short[] registers = client
                    .ReadHoldingRegisters<short>(unitId, 0, ModbusMap.HoldingRegisterCount)
                    .ToArray();

                byte[] coils = client
                    .ReadCoils(unitId, 0, ModbusMap.CoilCount)
                    .ToArray();

                short rawState = registers[ModbusMap.StateRegister];
                if (rawState < 0 || rawState > 2)
                {
                    throw new InvalidDataException($"Stato Modbus non valido ({rawState}) per {machineCode}.");
                }

                return new PlcMachineSnapshot(
                    MachineCode: machineCode,
                    UnitId: unitId,
                    State: (MachineState)(byte)rawState,
                    GoodPartsCounter: unchecked((ushort)registers[ModbusMap.GoodPartsRegister]),
                    ScrapPartsCounter: unchecked((ushort)registers[ModbusMap.ScrapPartsRegister]),
                    TemperatureCelsius: ModbusMap.FromRawTemperatureX10(registers[ModbusMap.TemperatureX10Register]),
                    SetpointCelsius: ModbusMap.FromRawTemperatureX10(registers[ModbusMap.SetpointX10Register]),
                    AlarmCode: (PlcAlarmCode)unchecked((ushort)registers[ModbusMap.AlarmCodeRegister]),
                    IsRunningCoil: (coils[0] & (1 << ModbusMap.IsRunningCoil)) != 0,
                    HasAlarmCoil: (coils[0] & (1 << ModbusMap.HasAlarmCoil)) != 0,
                    OverTemperatureCoil: (coils[0] & (1 << ModbusMap.OverTemperatureCoil)) != 0,
                    TimestampUtc: DateTime.UtcNow);
            }, cancellationToken);
        }
        catch
        {
            DisconnectInternal();
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SendCommandAsync(byte unitId, PlcCommand command, CancellationToken cancellationToken)
    {
        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            await Task.Run(() =>
            {
                var client = EnsureConnectedInternal();
                client.WriteSingleRegister(unitId, ModbusMap.CommandRegister, unchecked((short)(ushort)command));
            }, cancellationToken);
        }
        catch
        {
            DisconnectInternal();
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task WriteSetpointAsync(byte unitId, decimal setpointCelsius, CancellationToken cancellationToken)
    {
        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            await Task.Run(() =>
            {
                var client = EnsureConnectedInternal();
                short rawSetpoint = ModbusMap.ToRawTemperatureX10(setpointCelsius);
                client.WriteSingleRegister(unitId, ModbusMap.SetpointX10Register, rawSetpoint);
            }, cancellationToken);
        }
        catch
        {
            DisconnectInternal();
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private ModbusTcpClient EnsureConnectedInternal()
    {
        if (_client is { IsConnected: true })
        {
            return _client;
        }

        DisconnectInternal();

        var client = new ModbusTcpClient
        {
            ReadTimeout = 1500,
            WriteTimeout = 1500
        };

        client.Connect(new IPEndPoint(IPAddress.Parse(_host), _port));
        _client = client;
        return client;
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
        _ioLock.Wait();
        try
        {
            DisconnectInternal();
        }
        finally
        {
            _ioLock.Release();
            _ioLock.Dispose();
        }
    }
}

