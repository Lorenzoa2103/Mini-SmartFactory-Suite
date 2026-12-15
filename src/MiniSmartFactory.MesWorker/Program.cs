using MiniSmartFactory.Contracts;
using MiniSmartFactory.Data;

// Scheletro di baseline (Fase 0) - Nella Fase 3 diventerà il Worker MES (polling Modbus + salvataggio SQL + Serilog).
Console.WriteLine($"[{SuiteDefaults.SuiteName}] MES Worker pronto per la Fase 3.");
Console.WriteLine($"Database previsto: {DatabaseDefaults.DefaultDatabaseName}");

