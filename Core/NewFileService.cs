using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MacDock.Core;

/// <summary>File type offered by the Start-menu "New file" companion. All files are created empty (UTF-8 friendly).</summary>
internal sealed record NewFilePreset(string Label, string Extension);

internal sealed class NewFileException : Exception
{
    public NewFileException(string message) : base(message) { }
}

/// <summary>
/// Pure file-creation rules for `MacDock.exe --new-file`. Kept out of the WPF window so names,
/// extension normalization and no-overwrite behavior can be unit tested without any UI.
/// </summary>
internal static class NewFileService
{
    public static readonly IReadOnlyList<NewFilePreset> Presets =
    [
        new("文本文档  .txt", ".txt"),
        new("Markdown  .md", ".md"),
        new("JSON  .json", ".json"),
        new("HTML  .html", ".html"),
        new("CSS  .css", ".css"),
        new("JavaScript  .js", ".js"),
        new("TypeScript  .ts", ".ts"),
        new("Python  .py", ".py"),
        new("C#  .cs", ".cs"),
        new("CSV  .csv", ".csv"),
        new("XML  .xml", ".xml"),
        new("YAML  .yml", ".yml"),
        new("PowerShell  .ps1", ".ps1"),
        new("批处理  .bat", ".bat"),
        new("空白文件（无扩展名）", ""),
    ];

    /// <summary>Validate a user-entered leaf name. Path separators and traversal are never accepted.</summary>
    public static string ValidateName(string? raw)
    {
        string name = (raw ?? "").Trim();
        if (name.Length == 0) throw new NewFileException("请输入文件名。");
        if (name is "." or "..") throw new NewFileException("文件名不能是 . 或 ..。");
        if (name.EndsWith('.') || name.EndsWith(' ')) throw new NewFileException("文件名不能以句点或空格结尾。");
        if (name.Length > 200) throw new NewFileException("文件名过长，请控制在 200 个字符以内。");
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
            throw new NewFileException("文件名包含 Windows 不允许的字符（例如 \\ / : * ? \" < > |）。");
        string stem = Path.GetFileNameWithoutExtension(name);
        if (IsReservedDeviceName(stem)) throw new NewFileException("该名称是 Windows 保留设备名，请换一个文件名。");
        return name;
    }

    /// <summary>Append the selected type's extension unless the name already ends with it. Empty extension = generic file.</summary>
    public static string WithExtension(string validName, string? extension)
    {
        string ext = (extension ?? "").Trim();
        if (ext.Length > 0 && !ext.StartsWith('.')) ext = "." + ext;
        if (ext.Length == 0 || validName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return validName;
        return validName + ext;
    }

    /// <summary>Resolve the final path inside <paramref name="directory"/> and reject invalid/traversal results.</summary>
    public static string ResolvePath(string? directory, string? rawName, string? extension)
    {
        string dir = (directory ?? "").Trim().Trim('"');
        if (dir.Length == 0) throw new NewFileException("请选择保存位置。");
        string fullDir;
        try { fullDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new NewFileException("保存位置无效，请重新选择文件夹。"); }
        if (!Directory.Exists(fullDir)) throw new NewFileException("保存位置不存在，请重新选择文件夹。");
        string finalName = WithExtension(ValidateName(rawName), extension);
        if (finalName.Length > 255) throw new NewFileException("完整文件名过长，请缩短名称或更换文件夹。");
        string fullPath = Path.GetFullPath(Path.Combine(fullDir, finalName));
        string prefix = fullDir + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new NewFileException("文件名不能包含路径或指向保存位置之外。");
        return fullPath;
    }

    /// <summary>Atomically create a new empty file; never overwrites an existing file or directory.</summary>
    public static string Create(string? directory, string? rawName, string? extension)
    {
        string fullPath = ResolvePath(directory, rawName, extension);
        try
        {
            using var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            return fullPath;
        }
        catch (IOException) when (File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            throw new NewFileException("同名文件或文件夹已存在，请换一个文件名。");
        }
        catch (UnauthorizedAccessException)
        {
            throw new NewFileException("没有权限在这个位置创建文件，请选择其它文件夹。");
        }
        catch (IOException ex)
        {
            throw new NewFileException("无法创建文件：" + ex.Message);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateDirectoryW(string path, IntPtr securityAttributes);

    /// <summary>Atomically create a new empty folder (Win32 CreateDirectory, never reusing an existing directory).</summary>
    public static string CreateFolder(string? directory, string? rawName)
    {
        string dir = (directory ?? "").Trim().Trim('"');
        if (dir.Length == 0) throw new NewFileException("请选择保存位置。");
        string fullDir;
        try { fullDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new NewFileException("保存位置无效，请重新选择文件夹。"); }
        if (!Directory.Exists(fullDir)) throw new NewFileException("保存位置不存在，请重新选择文件夹。");
        string name = ValidateName(rawName);
        string fullPath = Path.GetFullPath(Path.Combine(fullDir, name));
        if (!fullPath.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new NewFileException("文件夹名不能包含路径或指向保存位置之外。");
        if (File.Exists(fullPath) || Directory.Exists(fullPath))
            throw new NewFileException("同名文件或文件夹已存在，请换一个名称。");
        if (!CreateDirectoryW(fullPath, IntPtr.Zero))
        {
            int err = Marshal.GetLastWin32Error();
            if (err is 80 or 183) throw new NewFileException("同名文件或文件夹已存在，请换一个名称。");
            if (err == 5) throw new NewFileException("没有权限在这个位置创建文件夹，请选择其它位置。");
            throw new NewFileException("无法创建文件夹：" + new System.ComponentModel.Win32Exception(err).Message);
        }
        return fullPath;
    }

    static bool IsReservedDeviceName(string stem)
    {
        string upper = stem.TrimEnd(' ').ToUpperInvariant();
        if (upper is "CON" or "PRN" or "AUX" or "NUL") return true;
        if (upper.Length == 4 && (upper.StartsWith("COM") || upper.StartsWith("LPT")))
            return upper[3] is >= '1' and <= '9';
        return false;
    }
}
