using System.Runtime.InteropServices;

namespace MacDock.Core;

/// <summary>
/// 进程父子关系快照（CreateToolhelp32Snapshot）。从 Dock 点启动时拿到的根进程 PID 可能因为提权/启动器包一层
/// 而和窗口所属进程不同名（实测 BandicamPortable.exe 提权重启后窗口属于子进程 bdcam.exe），
/// 所以判断"应用窗口出来了没有"沿父进程链找，而不是看窗口 exe 是否等于固定项目标。
/// </summary>
internal sealed class ProcessTree
{
    public readonly record struct Node(uint ParentPid, string ExeName);

    readonly Dictionary<uint, Node> _nodes;

    public ProcessTree(Dictionary<uint, Node> nodes) => _nodes = nodes;

    public static ProcessTree Empty { get; } = new([]);

    public bool IsEmpty => _nodes.Count == 0;

    public static ProcessTree Take()
    {
        const uint TH32CS_SNAPPROCESS = 0x00000002;
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return Empty;
        try
        {
            var nodes = new Dictionary<uint, Node>();
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref entry)) return Empty;
            do
            {
                nodes[entry.th32ProcessID] = new Node(entry.th32ParentProcessID, entry.szExeFile ?? "");
            } while (Process32NextW(snap, ref entry));
            return new ProcessTree(nodes);
        }
        finally { CloseHandle(snap); }
    }

    /// <summary>
    /// 窗口进程是否属于这次启动：pid 本身在 <paramref name="roots"/>，或者它的祖先进程里有根 PID / 根 exe 名。
    /// exe 名只作为拿不到 hProcess 时的兜底（提权 shell 启动在少数系统返回空句柄）。
    /// </summary>
    public bool Matches(uint pid, IReadOnlySet<uint>? roots, string? rootExeName)
    {
        if (pid == 0) return false;
        bool hasRoots = roots is { Count: > 0 };
        bool byName = !hasRoots && !string.IsNullOrEmpty(rootExeName);
        if (!hasRoots && !byName) return false;
        uint cur = pid;
        var seen = new HashSet<uint>();
        for (int depth = 0; depth < 64 && cur != 0; depth++)
        {
            if (!seen.Add(cur)) return false;
            if (hasRoots && roots!.Contains(cur)) return true;
            if (!_nodes.TryGetValue(cur, out var node)) return false;
            if (byName && string.Equals(node.ExeName, rootExeName, StringComparison.OrdinalIgnoreCase))
                return true;
            uint parent = node.ParentPid;
            if (parent == 0 || parent == cur) return false;
            cur = parent;
        }
        return false;
    }

    /// <summary>这次启动的进程树里是否还有任何活着的进程（启动器退出且没有子进程 = 应用没起来或已退出）。</summary>
    public bool IsAlive(IReadOnlySet<uint>? roots, string? rootExeName)
    {
        if (roots is not { Count: > 0 } && string.IsNullOrEmpty(rootExeName)) return false;
        foreach (uint pid in _nodes.Keys)
            if (Matches(pid, roots, rootExeName)) return true;
        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string? szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr hObject);
}
