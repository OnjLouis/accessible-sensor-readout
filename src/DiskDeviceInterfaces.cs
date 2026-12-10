using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

internal static class DiskDeviceInterfaces
{
    internal static readonly Guid ClassId = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b");
    private const uint PresentInterfaces = 0;
    private const uint Success = 0;
    private const uint BufferSmall = 0x1A;
    private const uint StringProperty = 0x12;
    private const int MaxInstanceIdChars = 200;
    private const int ListAttempts = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct DevicePropertyKey
    {
        internal Guid Format;
        internal uint Id;
    }

    internal static IEnumerable<KeyValuePair<string, string>> GetPresent()
    {
        var classId = ClassId;
        var instanceId = new DevicePropertyKey
        {
            Format = new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"),
            Id = 256
        };
        for (var attempt = 0; attempt < ListAttempts; attempt++)
        {
            uint length;
            if (CM_Get_Device_Interface_List_Size(out length, ref classId, null, PresentInterfaces) != Success ||
                length <= 1)
                yield break;

            var paths = new char[length];
            var result = CM_Get_Device_Interface_List(ref classId, null, paths, length, PresentInterfaces);
            if (result == BufferSmall) continue;
            if (result != Success) yield break;

            var property = new byte[MaxInstanceIdChars * sizeof(char)];
            foreach (var path in new string(paths).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                uint type;
                var size = (uint)property.Length;
                if (CM_Get_Device_Interface_Property(path, ref instanceId, out type, property, ref size, 0) == Success &&
                    type == StringProperty && size > sizeof(char) && size <= property.Length && size % sizeof(char) == 0)
                {
                    var id = Encoding.Unicode.GetString(property, 0, (int)size - sizeof(char));
                    yield return new KeyValuePair<string, string>(path, id);
                }
            }
            yield break;
        }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_List_Size(out uint bufferLength,
        ref Guid interfaceClass, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_List(ref Guid interfaceClass, string deviceId,
        [Out] char[] buffer, uint bufferLength, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_Property(string path, ref DevicePropertyKey property,
        out uint propertyType, [Out] byte[] buffer, ref uint bufferSize, uint flags);
}
