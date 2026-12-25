using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace MacDock.Core;

/// <summary>
/// 更新安装包启动前的 Authenticode 校验：latest.json 里的 SHA-256 与安装包同源，只证明“下到的没被改”，
/// 这里再确认文件确实带着与当前运行程序相同的发布证书签名，且签名摘要有效。
/// </summary>
internal static class Authenticode
{
    // WinVerifyTrust 返回值：签名有效但证书链不被信任（自签名证书常见）；只放行这一种“哈希已验过”的失败。
    const int CERT_E_UNTRUSTEDROOT = unchecked((int)0x800B0109);

    static readonly Guid ActionVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WINTRUST_FILE_INFO
    {
        public int cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WINTRUST_DATA
    {
        public int cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public int dwUIChoice;
        public int fdwRevocationChecks;
        public int dwUnionChoice;
        public IntPtr pFile;
        public int dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public int dwProvFlags;
        public int dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

    static string? SignerThumbprint(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
#pragma warning disable SYSLIB0057 // only way to read the signer certificate of a PE file from the BCL
            using var cert = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return cert.GetCertHashString();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>安装包必须带着与当前运行程序相同的发布证书签名，且签名摘要有效。</summary>
    public static bool VerifyUpdatePackage(string path, out string error)
    {
        error = "";
        string? actual = SignerThumbprint(path);
        if (actual is null)
        {
            error = "the update package is not signed";
            return false;
        }
        string? current = SignerThumbprint(Environment.ProcessPath);
        if (current is null || !string.Equals(current, actual, StringComparison.OrdinalIgnoreCase))
        {
            error = "the update package signer does not match the running executable";
            return false;
        }

        IntPtr filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            var file = new WINTRUST_FILE_INFO { cbStruct = Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
            Marshal.StructureToPtr(file, filePtr, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,          // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1,       // WTD_CHOICE_FILE
                pFile = filePtr,
                dwStateAction = 0,       // WTD_STATEACTION_VERIFY
            };
            Guid action = ActionVerifyV2;
            int result = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            data.dwStateAction = 2;      // WTD_STATEACTION_CLOSE
            WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            if (result == 0 || result == CERT_E_UNTRUSTEDROOT) return true;
            error = $"Authenticode verification failed (0x{result:X8})";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            Marshal.DestroyStructure<WINTRUST_FILE_INFO>(filePtr);
            Marshal.FreeHGlobal(filePtr);
        }
    }
}
