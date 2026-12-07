using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using ScanJet.Core.Interop;

namespace ScanJet.Core;

/// <summary>
/// Raw access to a USB scanner bound to the inbox usbscan.sys driver.
/// ReadFile/WriteFile on the device handle go to the first bulk IN / bulk OUT pipe.
/// All I/O is overlapped so every transfer can time out or be cancelled.
/// </summary>
public sealed unsafe class UsbScanDevice : IDisposable
{
    /// <summary>GUID_DEVINTERFACE_IMAGE, registered by usbscan.sys.</summary>
    public static readonly Guid ImageInterfaceGuid = new("6bdd1fc6-810f-11d0-bec7-08002be2092f");

    /// <summary>HP ScanJet 5200C (C7710A).</summary>
    public const string ScanJet5200CHardwareId = "vid_03f0&pid_0401";

    private readonly SafeFileHandle _handle;
    private readonly ManualResetEvent _ioEvent = new(false);
    private readonly Lock _ioLock = new();

    public string DevicePath { get; }

    private UsbScanDevice(string devicePath, SafeFileHandle handle)
    {
        DevicePath = devicePath;
        _handle = handle;
    }

    /// <summary>Lists device paths of present usbscan devices, optionally filtered by a "vid_xxxx&amp;pid_xxxx" fragment.</summary>
    public static IReadOnlyList<string> FindDevicePaths(string? hardwareIdFilter = ScanJet5200CHardwareId)
    {
        var result = new List<string>();
        nint set = Native.SetupDiGetClassDevs(ImageInterfaceGuid, 0, 0, Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
        if (set == Native.INVALID_HANDLE_VALUE)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "SetupDiGetClassDevs failed");
        try
        {
            var data = new Native.SP_DEVICE_INTERFACE_DATA { cbSize = sizeof(Native.SP_DEVICE_INTERFACE_DATA) };
            for (uint i = 0; Native.SetupDiEnumDeviceInterfaces(set, 0, ImageInterfaceGuid, i, ref data); i++)
            {
                Native.SetupDiGetDeviceInterfaceDetail(set, ref data, null, 0, out int required, 0);
                if (required <= 0) continue;
                var detail = new byte[required];
                string path;
                fixed (byte* buffer = detail)
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize: 8 on 64-bit, 6 on 32-bit.
                    *(int*)buffer = IntPtr.Size == 8 ? 8 : 6;
                    if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, required, out _, 0)) continue;
                    path = new string((char*)(buffer + 4));
                }
                if (hardwareIdFilter is null || path.Contains(hardwareIdFilter, StringComparison.OrdinalIgnoreCase))
                    result.Add(path);
            }
        }
        finally
        {
            Native.SetupDiDestroyDeviceInfoList(set);
        }
        return result;
    }

    public static UsbScanDevice Open(string devicePath)
    {
        var handle = Native.CreateFile(devicePath, Native.GENERIC_READ | Native.GENERIC_WRITE, 0, 0,
            Native.OPEN_EXISTING, Native.FILE_FLAG_OVERLAPPED, 0);
        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new Win32Exception(err, $"Cannot open scanner '{devicePath}' (is another program using it?)");
        }
        return new UsbScanDevice(devicePath, handle);
    }

    /// <summary>Opens the first HP ScanJet 5200C found.</summary>
    public static UsbScanDevice OpenFirst()
    {
        var paths = FindDevicePaths();
        if (paths.Count == 0)
            throw new ScannerNotFoundException("No HP ScanJet 5200C found. Is it connected, switched on, and using the usbscan driver?");
        return Open(paths[0]);
    }

    public void Write(ReadOnlySpan<byte> data, int timeoutMs, CancellationToken ct = default)
    {
        fixed (byte* p = data)
        {
            int written = Transfer(p, data.Length, write: true, timeoutMs, ct);
            if (written != data.Length)
                throw new IOException($"Short write to scanner: {written} of {data.Length} bytes.");
        }
    }

    /// <summary>Reads up to buffer.Length bytes from the bulk IN pipe. Throws <see cref="TimeoutException"/> if nothing arrives in time.</summary>
    public int Read(Span<byte> buffer, int timeoutMs, CancellationToken ct = default)
    {
        fixed (byte* p = buffer)
            return Transfer(p, buffer.Length, write: false, timeoutMs, ct);
    }

    /// <summary>Discards anything left in the IN pipe (e.g. after an aborted scan).</summary>
    public int Drain(int quietMs = 300)
    {
        var buf = new byte[32768];
        int total = 0;
        while (true)
        {
            try
            {
                int n = Read(buf, quietMs);
                if (n == 0) return total;
                total += n;
            }
            catch (TimeoutException)
            {
                return total;
            }
        }
    }

    /// <summary>Cancels pending I/O and clears stalls on all pipes (usbscan IOCTL_CANCEL_IO + IOCTL_RESET_PIPE).</summary>
    public void ResetPipes()
    {
        lock (_ioLock)
        {
            Ioctl(Native.IOCTL_CANCEL_IO, Native.PIPE_TYPE_ALL);
            Ioctl(Native.IOCTL_RESET_PIPE, Native.PIPE_TYPE_ALL);
        }
    }

    private void Ioctl(uint code, int pipeType)
    {
        _ioEvent.Reset();
        NativeOverlapped ov = default;
        ov.EventHandle = _ioEvent.SafeWaitHandle.DangerousGetHandle();
        int returned = 0;
        if (!Native.DeviceIoControl(_handle, code, &pipeType, sizeof(int), null, 0, null, &ov))
        {
            int err = Marshal.GetLastPInvokeError();
            if (err != Native.ERROR_IO_PENDING) throw new Win32Exception(err, $"DeviceIoControl 0x{code:X8} failed");
            if (!_ioEvent.WaitOne(5000))
            {
                Native.CancelIoEx(_handle, &ov);
                Native.GetOverlappedResult(_handle, &ov, &returned, true);
                throw new TimeoutException($"DeviceIoControl 0x{code:X8} timed out.");
            }
        }
        if (!Native.GetOverlappedResult(_handle, &ov, &returned, false))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"DeviceIoControl 0x{code:X8} failed");
    }

    private int Transfer(byte* buffer, int count, bool write, int timeoutMs, CancellationToken ct)
    {
        lock (_ioLock)
        {
            _ioEvent.Reset();
            NativeOverlapped ov = default;
            ov.EventHandle = _ioEvent.SafeWaitHandle.DangerousGetHandle();
            int transferred = 0;

            bool ok = write
                ? Native.WriteFile(_handle, buffer, count, null, &ov)
                : Native.ReadFile(_handle, buffer, count, null, &ov);
            if (!ok)
            {
                int err = Marshal.GetLastPInvokeError();
                if (err != Native.ERROR_IO_PENDING)
                    throw new Win32Exception(err, write ? "Scanner write failed" : "Scanner read failed");

                int signalled = WaitHandle.WaitAny([_ioEvent, ct.WaitHandle], timeoutMs);
                if (signalled != 0)
                {
                    Native.CancelIoEx(_handle, &ov);
                    // Wait for the cancel to complete so the buffer and OVERLAPPED are no longer in use.
                    if (Native.GetOverlappedResult(_handle, &ov, &transferred, true))
                        return transferred; // completed just before the cancel took effect
                    ct.ThrowIfCancellationRequested();
                    throw new TimeoutException($"Scanner {(write ? "write" : "read")} timed out after {timeoutMs} ms.");
                }
            }

            if (!Native.GetOverlappedResult(_handle, &ov, &transferred, false))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), write ? "Scanner write failed" : "Scanner read failed");
            return transferred;
        }
    }

    public void Dispose()
    {
        _handle.Dispose();
        _ioEvent.Dispose();
    }
}

public sealed class ScannerNotFoundException(string message) : Exception(message);
