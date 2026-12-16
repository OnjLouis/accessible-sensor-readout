using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using SensorReadout.PluginSdk;

namespace SensorReadout.MinisforumUm790
{
    public sealed class Um790PlugIn : ISensorReadoutPlugin, IPluginLifecycle
    {
        private readonly object sync = new object();
        private EcReader reader;
        private SensorReading[] readings = new SensorReading[0];
        private DateTime nextRead;
        private bool supported;
        private bool checkedPlatform;

        public PluginInfo Info
        {
            get
            {
                return new PluginInfo
                {
                    Id = "sensorreadout.minisforum.um790pro",
                    Name = "Minisforum UM790 Pro",
                    Version = "0.1.0",
                    Author = "Patryk (Pates2004)",
                    Description = "Embedded-controller fan speeds and temperatures."
                };
            }
        }

        public IEnumerable<SensorReading> GetReadings(IPluginContext context)
        {
            lock (sync)
            {
                if (!checkedPlatform)
                {
                    checkedPlatform = true;
                    supported = HardwareIdentity.IsSupported();
                    if (!supported && context.DiagnosticsMode)
                        context.Log("Info", "The UM790 Pro BIOS and EC identifiers did not match.");
                }
                if (!supported || DateTime.UtcNow < nextRead)
                    return readings;

                try
                {
                    if (reader == null)
                        reader = new EcReader();
                    readings = reader.Read();
                    nextRead = DateTime.UtcNow.AddSeconds(3);
                }
                catch (Exception ex)
                {
                    readings = new SensorReading[0];
                    nextRead = DateTime.UtcNow.AddSeconds(30);
                    context.Log("Warning", "UM790 Pro EC readings unavailable: " + ex.Message);
                    if (reader != null)
                    {
                        reader.Dispose();
                        reader = null;
                    }
                    if (ex is PlatformNotSupportedException || ex is EcSelectorException)
                        supported = false;
                }
                return readings;
            }
        }

        public void Shutdown()
        {
            lock (sync)
            {
                if (reader != null)
                {
                    reader.Dispose();
                    reader = null;
                }
                readings = new SensorReading[0];
                nextRead = DateTime.MinValue;
            }
        }
    }

    internal static class HardwareIdentity
    {
        private const uint RawSmbios = 0x52534D42;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetSystemFirmwareTable(uint provider, uint table, [Out] byte[] buffer, uint size);

        internal static bool IsSupported()
        {
            if (!Environment.Is64BitProcess)
                return false;
            using (var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
            {
                if (bios == null || !Matches(bios, "BaseBoardProduct", "F7BSC")
                    || !Matches(bios, "BaseBoardVersion", "Default string")
                    || !Matches(bios, "SystemProductName", "Venus series")
                    || !Matches(bios, "BIOSVersion", "1.09")
                    || !Matches(bios, "BIOSReleaseDate", "11/20/2023"))
                    return false;
            }

            uint size = GetSystemFirmwareTable(RawSmbios, 0, null, 0);
            if (size < 8 || size > 1024 * 1024)
                return false;
            var raw = new byte[size];
            uint received = GetSystemFirmwareTable(RawSmbios, 0, raw, size);
            return received == size && MatchesEcVersion(raw);
        }

        internal static bool MatchesEcVersion(byte[] raw)
        {
            if (raw.Length < 8)
                return false;
            uint length = BitConverter.ToUInt32(raw, 4);
            if (length > raw.Length - 8)
                return false;
            int end = 8 + (int)length;
            int offset = 8;
            while (offset + 4 <= end)
            {
                int structureLength = raw[offset + 1];
                if (structureLength < 4 || structureLength > end - offset)
                    return false;
                if (raw[offset] == 0)
                    return structureLength >= 24 && raw[offset + 22] == 2 && raw[offset + 23] == 6;

                offset += structureLength;
                while (offset + 1 < end && (raw[offset] != 0 || raw[offset + 1] != 0))
                    offset++;
                offset += 2;
            }
            return false;
        }

        private static bool Matches(RegistryKey key, string property, string expected)
        {
            object value = key.GetValue(property);
            var options = value as string[] ?? new[] { value as string };
            return Array.Exists(options, item => item != null
                && string.Equals(item.Trim(), expected, StringComparison.OrdinalIgnoreCase));
        }
    }

    internal sealed class EcSelectorException : IOException
    {
        internal EcSelectorException(Exception inner) : base("Could not park the EC index port.", inner) { }
    }

    internal sealed class EcReader : IDisposable
    {
        private readonly PawnLpc lpc;
        private readonly Mutex isa;
        private const string Device = "Minisforum UM790 Pro";

        internal EcReader()
        {
            lpc = new PawnLpc();
            try { isa = new Mutex(false, @"Global\Access_ISABUS.HTP.Method"); }
            catch { lpc.Dispose(); throw; }
        }

        internal SensorReading[] Read()
        {
            bool held = false;
            try
            {
                try { held = isa.WaitOne(120); }
                catch (AbandonedMutexException) { held = true; }
                if (!held)
                    throw new TimeoutException("The shared ISA bus is busy.");

                lpc.Select();
                ConfirmController();
                var result = new List<SensorReading>();
                Add(result, "Fan", "CPU Fan", "fan/0", ReadRpm(0x181e), "RPM");
                Add(result, "Fan", "Memory/SSD Fan", "fan/1", ReadRpm(0x1820), "RPM");
                Add(result, "Temperature", "CPU (EC)", "temperature/0", ReadTemperature(0x0309), "°C");
                Add(result, "Temperature", "System (EC)", "temperature/1", ReadTemperature(0x0305), "°C");
                return result.ToArray();
            }
            finally
            {
                if (held)
                    isa.ReleaseMutex();
            }
        }

        private void ConfirmController()
        {
            if (lpc.ReadConfigurationByte(0x20) != 0x55 || lpc.ReadConfigurationByte(0x21) != 0x71)
                throw new PlatformNotSupportedException("Unexpected Super I/O product identifier.");
            byte revision = lpc.ReadConfigurationByte(0x22);
            if (revision == 0 || revision == 255 || lpc.ReadEcByte(0x2000) != 0x55
                || lpc.ReadEcByte(0x2001) != 0x71 || lpc.ReadEcByte(0x2002) != revision
                || lpc.ReadEcByte(0x200d) != 0x43 || lpc.ReadEcByte(0x180c) != 0x14
                || lpc.ReadEcByte(0x1841) != 0x7f)
                throw new PlatformNotSupportedException("Unexpected IT5571 controller signature.");
        }

        private int? ReadRpm(ushort address)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                byte low = lpc.ReadEcByte(address);
                byte high = lpc.ReadEcByte((ushort)(address + 1));
                if (low == lpc.ReadEcByte(address))
                    return DecodeRpm(low, high);
            }
            return null;
        }

        internal static int? DecodeRpm(byte low, byte high)
        {
            int ticks = low + 256 * high;
            if (ticks == 0)
                return 0;
            int rpm = 2156250 / ticks;
            return ticks == 65535 || rpm > 10000 ? (int?)null : rpm;
        }

        private int? ReadTemperature(ushort address)
        {
            byte value = lpc.ReadEcByte(address);
            return value > 0 && value <= 115 ? value : (int?)null;
        }

        private static void Add(List<SensorReading> rows, string type, string name, string sensor, int? value, string unit)
        {
            if (!value.HasValue)
                return;
            rows.Add(new SensorReading
            {
                Type = type,
                Hardware = Device,
                Name = name,
                Identifier = "minisforum/um790pro/" + sensor,
                Value = value.Value,
                DisplayValue = value.Value.ToString(CultureInfo.CurrentCulture) + " " + unit,
                Source = "Minisforum UM790 Pro EC"
            });
        }

        public void Dispose()
        {
            try { lpc.Dispose(); }
            finally { isa.Dispose(); }
        }
    }
}
