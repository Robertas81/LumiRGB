using System.Runtime.InteropServices;

namespace LumiRGB.Core.NvApi;

/// <summary>
/// Thin P/Invoke layer over NVIDIA's NVAPI (nvapi64.dll, shipped with the graphics driver).
/// NVAPI only exports a couple of loader functions, so every real entry point has to be
/// resolved through nvapi_QueryInterface(). This is the same official, user-mode path
/// OpenRGB uses — no kernel driver is involved, so Windows Memory Integrity stays happy.
/// </summary>
internal static class NvApiNative
{
    private const string Dll = "nvapi64.dll";

    // NVAPI function IDs (stable public ABI constants from NVIDIA's headers).
    private const uint FnInitialize         = 0x0150E828;
    private const uint FnEnumPhysicalGpus   = 0xE5AC921F;
    private const uint FnGetPciIdentifiers  = 0x2DDFB66E;
    private const uint FnI2cWriteEx         = 0x283AC65A;
    private const uint FnI2cReadEx          = 0x4D7B0709;

    internal const int NvApiOk = 0;

    [StructLayout(LayoutKind.Sequential)]
    internal struct NvI2cInfoV3
    {
        public uint version;          // MAKE_NVAPI_VERSION(NV_I2C_INFO_V3, 3) == 0x00030040 (sizeof = 64 incl. padding)
        public uint displayMask;
        public byte bIsDDCPort;
        public byte i2cDevAddress;    // 8-bit style address doubled (0x75 -> 0xEA)
        public IntPtr pbI2cRegAddress;
        public uint regAddrSize;
        public IntPtr pbData;
        public uint cbSize;
        public uint i2cSpeed;         // 0xFFFF = use default
        public uint i2cSpeedKhz;
        public byte portId;
        public uint bIsPortIdSet;
    }

    private delegate int Fn_Initialize();
    private delegate int Fn_EnumPhysicalGPUs(IntPtr[] handles, out int count);
    private delegate int Fn_GetPCIIdentifiers(IntPtr hPhysicalGpu, out uint deviceId, out uint subSystemId, out uint revisionId, out uint extendedDeviceId);
    private delegate int Fn_I2CWriteEx(IntPtr hPhysicalGpu, ref NvI2cInfoV3 pI2cInfo, out uint pResult);
    private delegate int Fn_I2CReadEx(IntPtr hPhysicalGpu, ref NvI2cInfoV3 pI2cInfo, out uint pResult);

    [DllImport(Dll, EntryPoint = "nvapi_QueryInterface")]
    private static extern IntPtr QueryInterface(uint id);

    private static Fn_Initialize? _initialize;
    private static Fn_EnumPhysicalGPUs? _enumGpus;
    private static Fn_GetPCIIdentifiers? _pciIds;
    private static Fn_I2CWriteEx? _i2cWrite;
    private static Fn_I2CReadEx? _i2cRead;

    // NVAPI/SMBus transactions are not safe to run concurrently; serialize them.
    private static readonly object IoLock = new();

    private static T? Resolve<T>(uint id) where T : class
    {
        IntPtr ptr = QueryInterface(id);
        return ptr == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    /// <summary>Initializes NVAPI and resolves every entry point we need. Returns false when unavailable.</summary>
    public static bool Initialize()
    {
        lock (IoLock)
        {
            _initialize = Resolve<Fn_Initialize>(FnInitialize);
            _enumGpus = Resolve<Fn_EnumPhysicalGPUs>(FnEnumPhysicalGpus);
            _pciIds = Resolve<Fn_GetPCIIdentifiers>(FnGetPciIdentifiers);
            _i2cWrite = Resolve<Fn_I2CWriteEx>(FnI2cWriteEx);
            _i2cRead = Resolve<Fn_I2CReadEx>(FnI2cReadEx);

            if (_initialize == null || _enumGpus == null || _pciIds == null || _i2cWrite == null || _i2cRead == null)
                return false;

            return _initialize() == NvApiOk;
        }
    }

    /// <summary>Enumerates all physical GPUs. Returns null when NVAPI reports an error.</summary>
    public static IntPtr[]? EnumerateGpus()
    {
        lock (IoLock)
        {
            if (_enumGpus == null) return null;
            var handles = new IntPtr[64];
            if (_enumGpus(handles, out int count) != NvApiOk || count <= 0 || count > handles.Length)
                return null;
            Array.Resize(ref handles, count);
            return handles;
        }
    }

    /// <summary>Returns (deviceId, subSystemId, revisionId, extendedDeviceId) for a GPU handle.</summary>
    public static (uint DeviceId, uint SubSystemId, uint RevisionId, uint ExtDeviceId)? GetPciIdentifiers(IntPtr gpu)
    {
        lock (IoLock)
        {
            if (_pciIds == null) return null;
            if (_pciIds(gpu, out uint dev, out uint sub, out uint rev, out uint ext) != NvApiOk)
                return null;
            return (dev, sub, rev, ext);
        }
    }

    /// <summary>
    /// Raw I2C block write to <paramref name="deviceAddress"/> (8-bit style, e.g. 0x75).
    /// Returns the NVAPI status code (0 = success).
    /// </summary>
    public static int I2cWrite(IntPtr gpu, byte deviceAddress, byte[] data)
    {
        return I2cTransfer(gpu, deviceAddress, data, write: true);
    }

    /// <summary>
    /// Raw I2C block read from <paramref name="deviceAddress"/>. On success the received
    /// bytes are copied into <paramref name="buffer"/>; returns the NVAPI status code.
    /// </summary>
    public static int I2cRead(IntPtr gpu, byte deviceAddress, byte[] buffer)
    {
        return I2cTransfer(gpu, deviceAddress, buffer, write: false);
    }

    private static int I2cTransfer(IntPtr gpu, byte deviceAddress, byte[] buffer, bool write)
    {
        if (buffer.Length == 0 || buffer.Length > 128) return unchecked((int)0x80000000);

        IntPtr mem = Marshal.AllocHGlobal(buffer.Length);
        try
        {
            Marshal.Copy(buffer, 0, mem, buffer.Length);

            var info = new NvI2cInfoV3
            {
                version = 0x00030040,          // verified against the live controller (NVAPI_INCOMPATIBLE_STRUCT_VERSION otherwise)
                displayMask = 0,
                bIsDDCPort = 0,
                i2cDevAddress = (byte)(deviceAddress << 1),
                pbI2cRegAddress = IntPtr.Zero,
                regAddrSize = 0,
                pbData = mem,
                cbSize = (uint)buffer.Length,
                i2cSpeed = 0xFFFF,
                i2cSpeedKhz = 0,
                portId = 1,
                bIsPortIdSet = 1,
            };

            lock (IoLock)
            {
                int status = write
                    ? (_i2cWrite ?? throw new InvalidOperationException("NVAPI not initialized")).Invoke(gpu, ref info, out _)
                    : (_i2cRead ?? throw new InvalidOperationException("NVAPI not initialized")).Invoke(gpu, ref info, out _);

                if (!write && status == NvApiOk)
                {
                    Marshal.Copy(mem, buffer, 0, buffer.Length);
                }
                return status;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(mem);
        }
    }
}