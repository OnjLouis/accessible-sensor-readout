using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SensorReadout.MinisforumUm790
{
    internal sealed class PawnLpc : IDisposable
    {
        private const ulong IndexPort = 0x2e;
        private const ulong DataPort = 0x2f;
        private const string ModuleResource = "LibreHardwareMonitor.Resources.PawnIo.LpcIO.bin";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr library, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr library);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int VersionCall(out uint version);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int OpenCall(out IntPtr device);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int LoadCall(IntPtr device, byte[] module, UIntPtr length);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        private delegate int ExecuteCall(IntPtr device, string command, ulong[] input, UIntPtr inputLength,
            [Out] ulong[] output, UIntPtr outputLength, out UIntPtr returned);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CloseCall(IntPtr device);

        private IntPtr library;
        private IntPtr device;
        private readonly ExecuteCall execute;
        private readonly CloseCall close;

        internal PawnLpc()
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIOLib.dll");
            if (!File.Exists(path))
                throw new FileNotFoundException("Install the official PawnIO driver first.", path);

            const uint libraryDirectoryAndSystem32 = 0x100 | 0x800;
            library = LoadLibraryEx(path, IntPtr.Zero, libraryDirectoryAndSystem32);
            if (library == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                var version = Bind<VersionCall>("pawnio_version");
                var open = Bind<OpenCall>("pawnio_open");
                var load = Bind<LoadCall>("pawnio_load");
                execute = Bind<ExecuteCall>("pawnio_execute");
                close = Bind<CloseCall>("pawnio_close");
                uint versionNumber;
                Check(version(out versionNumber), "version");
                if (versionNumber >> 16 != 2)
                    throw new PlatformNotSupportedException("This plug-in requires PawnIO 2.x.");

                byte[] module = ReadModule();
                Check(open(out device), "open");
                if (device == IntPtr.Zero)
                    throw new IOException("PawnIO did not return a device handle.");
                Check(load(device, module, new UIntPtr((uint)module.Length)), "load LPCIO module");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private T Bind<T>(string name) where T : class
        {
            IntPtr address = GetProcAddress(library, name);
            if (address == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "PawnIO export unavailable: " + name);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        private static byte[] ReadModule()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "LibreHardwareMonitorLib.dll");
            var assembly = Assembly.LoadFrom(path);
            using (var stream = assembly.GetManifestResourceStream(ModuleResource))
            {
                if (stream == null)
                    throw new PlatformNotSupportedException("The bundled LibreHardwareMonitor library has no LPCIO module.");
                using (var buffer = new MemoryStream())
                {
                    stream.CopyTo(buffer);
                    return buffer.ToArray();
                }
            }
        }

        internal void Select()
        {
            Run("ioctl_select_slot", 0);
        }

        internal byte ReadConfigurationByte(byte index)
        {
            try { return GetByte(index); }
            finally { Park(false); }
        }

        internal byte ReadEcByte(ushort address)
        {
            try
            {
                SetSelector(IndexPort, 0x11);
                SetSelector(DataPort, (byte)(address >> 8));
                SetSelector(IndexPort, 0x10);
                SetSelector(DataPort, (byte)address);
                SetSelector(IndexPort, 0x12);
                return GetByte(DataPort);
            }
            finally { Park(true); }
        }

        // The EC reads require index selection. Only send selector values here;
        // no operation writes the EC data register or changes fan policy.
        private void SetSelector(ulong port, byte value)
        {
            Run("ioctl_superio_outb", port, value);
        }

        private void Park(bool selectedEcAddress)
        {
            try
            {
                try
                {
                    if (selectedEcAddress)
                        SetSelector(IndexPort, 0x10);
                }
                finally { Run("ioctl_pio_outb", IndexPort, 0x20); }
            }
            catch (Exception ex) { throw new EcSelectorException(ex); }
        }

        private byte GetByte(ulong selector)
        {
            var output = new ulong[1];
            UIntPtr returned;
            Check(execute(device, "ioctl_superio_inb", new[] { selector }, new UIntPtr(1), output, new UIntPtr(1), out returned), "read LPC byte");
            if (returned.ToUInt64() != 1 || output[0] > byte.MaxValue)
                throw new IOException("Unexpected LPC byte response.");
            return (byte)output[0];
        }

        private void Run(string command, params ulong[] input)
        {
            UIntPtr returned;
            Check(execute(device, command, input, new UIntPtr((uint)input.Length), new ulong[0], UIntPtr.Zero, out returned), command);
        }

        private static void Check(int status, string operation)
        {
            if (status < 0)
                throw new IOException("PawnIO " + operation + " failed (0x" + status.ToString("X8") + ").");
        }

        public void Dispose()
        {
            try
            {
                if (device != IntPtr.Zero && close != null)
                    close(device);
            }
            finally
            {
                device = IntPtr.Zero;
                if (library != IntPtr.Zero)
                    FreeLibrary(library);
                library = IntPtr.Zero;
            }
        }
    }
}
