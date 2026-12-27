namespace HandBrakeWPF.Services.Queue
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.InteropServices;
    using System.Text;

    using HandBrake.App.Core.Utilities;
    using HandBrake.Interop.Interop;
    using HandBrake.Interop.Interop.Interfaces.Model.Encoders;
    using HandBrakeWPF.Utilities;

    internal sealed record NvencDevice(string CudaId, string Name)
    {
        public static bool CanRoute(HBVideoEncoder encoder) =>
            encoder?.IsNVEnc == true && (encoder.IsH264 || encoder.ShortName.Contains("265"));

        public static IReadOnlyList<NvencDevice> FindPair()
        {
            if (!Portable.IsProcessIsolationEnabled() || !HandBrakeHardwareEncoderHelper.IsNVEncH264Available ||
                SystemInfo.MaximumSimultaneousInstancesSupported < 2)
            {
                return Array.Empty<NvencDevice>();
            }

            try
            {
                if (CuInit(0) != 0 || CuDeviceGetCount(out int count) != 0 || count < 2)
                {
                    return Array.Empty<NvencDevice>();
                }

                var devices = new List<NvencDevice>();
                for (int index = 0; index < count && devices.Count < 2; index++)
                {
                    var uuid = new byte[16];
                    var name = new byte[128];
                    if (CuDeviceGet(out int device, index) != 0 || CuDeviceGetUuid(uuid, device) != 0 ||
                        CuDeviceGetName(name, name.Length, device) != 0)
                    {
                        continue;
                    }

                    string hex = Convert.ToHexString(uuid).ToLowerInvariant();
                    string id = $"GPU-{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
                    devices.Add(new NvencDevice(id, Encoding.UTF8.GetString(name).TrimEnd('\0')));
                }

                return devices.Count == 2 ? devices : Array.Empty<NvencDevice>();
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                return Array.Empty<NvencDevice>();
            }
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvcuda.dll", EntryPoint = "cuInit")]
        private static extern int CuInit(uint flags);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGetCount")]
        private static extern int CuDeviceGetCount(out int count);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGet")]
        private static extern int CuDeviceGet(out int device, int ordinal);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGetUuid")]
        private static extern int CuDeviceGetUuid([Out] byte[] uuid, int device);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGetName")]
        private static extern int CuDeviceGetName([Out] byte[] name, int length, int device);
    }
}
