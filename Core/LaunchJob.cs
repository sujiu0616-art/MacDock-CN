using System.Runtime.InteropServices;

namespace MacDock.Core;

/// <summary>
/// 本次从 Dock 启动的进程 Job 集合：子进程默认继承 Job，父启动器退出后仍能列出仍在运行的进程 ID。
/// 只做观察（不设 kill-on-close 等限制，关闭句柄不影响应用运行）；提权/broker 启动可能拒绝分配，失败就退回 ProcessTree。
/// </summary>
internal sealed class LaunchJob : IDisposable
{
    const int JobObjectBasicProcessIdList = 3;

    IntPtr _handle;

    LaunchJob(IntPtr handle) => _handle = handle;

    /// <summary>把已启动进程挂进新建的 Job；没有权限或已被其它 Job 限制时返回 null。</summary>
    public static LaunchJob? TryAttach(IntPtr processHandle)
    {
        if (processHandle == IntPtr.Zero) return null;
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return null;
        if (!AssignProcessToJobObject(job, processHandle))
        {
            CloseHandle(job);
            return null;
        }
        return new LaunchJob(job);
    }

    /// <summary>Job 里当前还活着的进程 PID；句柄已释放或查询失败返回空数组。</summary>
    public uint[] ProcessIds()
    {
        if (_handle == IntPtr.Zero) return [];
        const int cap = 256;
        int size = 8 + cap * IntPtr.Size;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(new byte[size], 0, buffer, size);
            if (!QueryInformationJobObject(_handle, JobObjectBasicProcessIdList, buffer, (uint)size, out _))
                return [];
            int count = Marshal.ReadInt32(buffer, 4);
            if (count <= 0 || count > cap) return [];
            var pids = new uint[count];
            for (int i = 0; i < count; i++)
                pids[i] = unchecked((uint)Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size).ToInt64());
            return pids;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        CloseHandle(_handle);
        _handle = IntPtr.Zero;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr jobAttributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool QueryInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length, out uint returnedLength);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr hObject);
}
