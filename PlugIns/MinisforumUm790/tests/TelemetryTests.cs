using System;

namespace SensorReadout.MinisforumUm790
{
    internal static class TelemetryTests
    {
        private static int Main()
        {
            var smbios = new byte[32];
            smbios[4] = 24;
            smbios[9] = 24;
            smbios[30] = 2;
            smbios[31] = 6;
            Require(HardwareIdentity.MatchesEcVersion(smbios), "EC 2.6 type 0 accepted");
            smbios[31] = 7;
            Require(!HardwareIdentity.MatchesEcVersion(smbios), "EC 2.7 rejected");
            smbios[9] = 23;
            smbios[31] = 6;
            Require(!HardwareIdentity.MatchesEcVersion(smbios), "Short structure rejected");
            smbios[4] = 255;
            Require(!HardwareIdentity.MatchesEcVersion(smbios), "Truncated SMBIOS rejected");
            Require(EcReader.DecodeRpm(0, 0) == 0, "Stopped fan");
            Require(EcReader.DecodeRpm(0, 4) == 2105, "Tachometer conversion");
            Require(!EcReader.DecodeRpm(255, 255).HasValue, "Uninitialized tachometer omitted");
            Require(!EcReader.DecodeRpm(1, 0).HasValue, "Implausible tachometer omitted");
            Console.WriteLine("UM790 Pro telemetry tests passed.");
            return 0;
        }

        private static void Require(bool condition, string name)
        {
            if (!condition)
                throw new InvalidOperationException(name);
        }
    }
}
