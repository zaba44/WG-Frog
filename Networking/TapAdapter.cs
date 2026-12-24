// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FrogVXLAN.Networking;

/// <summary>
/// An open TAP-Windows6 adapter. The driver allows one handle at a time and, once it is closed (also when the program
/// crashes), reports an unplugged cable by itself; the adapter's address and routes disappear then.
/// </summary>
public sealed unsafe partial class TapAdapter : IFrameAdapter
{
    // Codes from tap-windows.h (MIT license).
    private const uint IoctlVersion = 0x00220008, IoctlMediaStatus = 0x00220018;

    private const int ReadCount = 16, WriteCount = 64, BufferSize = 2048;
    private const int ERROR_IO_PENDING = 997;
    private const uint Infinite = 0xFFFFFFFF;

    private readonly SafeFileHandle _handle;
    private readonly ManualResetEvent _stop = new(false);
    private readonly nint _stopHandle;
    private readonly IoOperation[] _reads, _writes;
    private int _nextReadSlot, _nextWriteSlot;
    private bool _released;

    /// <summary>One pending operation: its own buffer, event and OVERLAPPED in unmanaged memory.</summary>
    private struct IoOperation
    {
        public byte* Buffer;
        public NativeOverlapped* Ov;
        public bool Pending;
    }

    public Version DriverVersion { get; }

    public TapAdapter(Guid id)
    {
        _handle = CreateFile($@"\\.\Global\{id:B}.tap", 0xC0000000, 0, 0, 3, 0x40000004, 0);
        if (_handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            throw new IOException(error switch
            {
                31 => T("Karta jest zajęta przez inny program (lub drugą kopię WG-Frog).", "The adapter is in use by another program (or a second copy of WG-Frog)."),
                2 => T("Karta nie odpowiada. Sprawdź, czy nie jest wyłączona w połączeniach sieciowych.", "The adapter is not responding. Check that it is not disabled in Network Connections."),
                _ => T("Nie udało się otworzyć karty: ", "Could not open the adapter: ") + new Win32Exception(error).Message,
            });
        }
        _stopHandle = _stop.SafeWaitHandle.DangerousGetHandle();
        _reads = Allocate(ReadCount);
        _writes = Allocate(WriteCount);
        try
        {
            uint* w = stackalloc uint[3];
            Ioctl(IoctlVersion, w, 12);
            DriverVersion = new Version((int)w[0], (int)w[1], (int)w[2]);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>"Cable plugged in": from now on Windows uses the adapter and, for example, asks DHCP for an address.</summary>
    public void ConnectCable()
    {
        uint state = 1;
        Ioctl(IoctlMediaStatus, &state, 4);
    }

    public int Read(Span<byte> buffer)
    {
        nint* wait = stackalloc nint[2];
        wait[0] = _stopHandle;
        while (true)
        {
            // The driver completes reads in the order they were submitted, so the order of frames is preserved.
            for (int i = 0; i < _reads.Length; i++)
            {
                ref IoOperation free = ref _reads[(_nextReadSlot + i) % _reads.Length];
                if (!free.Pending && !Submit(ref free, ReadFile(_handle, free.Buffer, BufferSize, null, free.Ov))) break;
            }
            ref IoOperation op = ref _reads[_nextReadSlot];
            if (!op.Pending)
            {
                if (_stop.WaitOne(100)) return 0;   // for example the adapter is briefly not ready after the computer wakes up
                continue;
            }
            wait[1] = op.Ov->EventHandle;
            if (WaitForMultipleObjects(2, wait, 0, Infinite) == 0) return 0;

            bool ok = GetOverlappedResult(_handle, op.Ov, out int n, 0) != 0;
            op.Pending = false;
            _nextReadSlot = (_nextReadSlot + 1) % _reads.Length;
            if (ok && n > 0)
            {
                new ReadOnlySpan<byte>(op.Buffer, n).CopyTo(buffer);
                return n;
            }
            if (_stop.WaitOne(10)) return 0;
        }
    }

    public bool Write(ReadOnlySpan<byte> frame)
    {
        if (frame.Length > BufferSize) return false;
        // The driver hands our buffer to the network stack without copying (issue 177 in its project),
        // so every pending write has its own buffer, reused only after completion.
        ref IoOperation op = ref _writes[_nextWriteSlot];
        if (op.Pending)
        {
            if (WaitForSingleObject(op.Ov->EventHandle, 100) != 0) return false;
            op.Pending = false;
        }
        frame.CopyTo(new Span<byte>(op.Buffer, BufferSize));
        _nextWriteSlot = (_nextWriteSlot + 1) % _writes.Length;
        return Submit(ref op, WriteFile(_handle, op.Buffer, frame.Length, null, op.Ov));
    }

    private static bool Submit(ref IoOperation op, int result)
    {
        op.Pending = result != 0 || Marshal.GetLastPInvokeError() == ERROR_IO_PENDING;
        return op.Pending;
    }

    public void Interrupt() => _stop.Set();

    public void Dispose()
    {
        if (_released) return;
        _released = true;
        _stop.Set();
        // The memory may be freed only when the driver is done with every buffer.
        CancelIoEx(_handle, null);
        Release(_reads);
        Release(_writes);
        _handle.Dispose();
        _stop.Dispose();
    }

    private void Ioctl(uint code, void* data, int size)
    {
        nint completed = CreateEvent(0, 1, 0, 0);
        try
        {
            NativeOverlapped ov = new() { EventHandle = completed };
            int ok = DeviceIoControl(_handle, code, data, size, data, size, null, &ov);
            if (ok == 0 && Marshal.GetLastPInvokeError() == ERROR_IO_PENDING)
                ok = GetOverlappedResult(_handle, &ov, out _, 1);
            if (ok == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally { CloseHandle(completed); }
    }

    private static IoOperation[] Allocate(int count)
    {
        var t = new IoOperation[count];
        for (int i = 0; i < count; i++)
        {
            t[i].Buffer = (byte*)NativeMemory.Alloc(BufferSize);
            t[i].Ov = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
            t[i].Ov->EventHandle = CreateEvent(0, 1, 0, 0);
        }
        return t;
    }

    private void Release(IoOperation[] operations)
    {
        foreach (IoOperation op in operations)
        {
            if (op.Pending) GetOverlappedResult(_handle, op.Ov, out _, 1);
            CloseHandle(op.Ov->EventHandle);
            NativeMemory.Free(op.Ov);
            NativeMemory.Free(op.Buffer);
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint mode, uint flags, nint pattern);
    [LibraryImport("kernel32.dll", EntryPoint = "CreateEventW")]
    private static partial nint CreateEvent(nint security, int manual, int state, nint name);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int ReadFile(SafeFileHandle h, byte* buffer, int count, int* read, NativeOverlapped* ov);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int WriteFile(SafeFileHandle h, byte* buffer, int count, int* written, NativeOverlapped* ov);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int DeviceIoControl(SafeFileHandle h, uint code, void* inputPtr, int inputSize, void* outputPtr, int outputSize, int* returned, NativeOverlapped* ov);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetOverlappedResult(SafeFileHandle h, NativeOverlapped* ov, out int count, int wait);
    [LibraryImport("kernel32.dll")] private static partial int CancelIoEx(SafeFileHandle h, NativeOverlapped* ov);
    [LibraryImport("kernel32.dll")] private static partial uint WaitForMultipleObjects(uint count, nint* handles, int all, uint ms);
    [LibraryImport("kernel32.dll")] private static partial uint WaitForSingleObject(nint handle, uint ms);
    [LibraryImport("kernel32.dll")] private static partial int CloseHandle(nint handle);
}
