using System.Runtime.InteropServices;
using System.Text;

namespace RobloxFleetManager.Native;

public static class DpapiHelper
{
    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DATA_BLOB
    {
        public int cbData;
        public nint pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        nint ppszDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);

    public static string ProtectString(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return string.Empty;
        byte[] input = Encoding.UTF8.GetBytes(plainText);
        nint inPtr = Marshal.AllocHGlobal(input.Length);
        DATA_BLOB inBlob = new() { cbData = input.Length, pbData = inPtr };
        DATA_BLOB outBlob = default;
        try
        {
            Marshal.Copy(input, 0, inPtr, input.Length);
            if (!CryptProtectData(ref inBlob, "RobloxFleetCookie", 0, 0, 0, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
                throw new InvalidOperationException("DPAPI CryptProtectData failed.");

            byte[] encrypted = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, encrypted, 0, outBlob.cbData);
            return "dpapi:" + Convert.ToBase64String(encrypted);
        }
        finally
        {
            Array.Clear(input, 0, input.Length);
            Marshal.FreeHGlobal(inPtr);
            if (outBlob.pbData != 0) LocalFree(outBlob.pbData);
        }
    }

    public static string UnprotectString(string encryptedText)
    {
        if (string.IsNullOrWhiteSpace(encryptedText)) return string.Empty;
        if (!encryptedText.StartsWith("dpapi:", StringComparison.Ordinal))
            return encryptedText;

        byte[] data = Convert.FromBase64String(encryptedText["dpapi:".Length..]);
        nint inPtr = Marshal.AllocHGlobal(data.Length);
        DATA_BLOB inBlob = new() { cbData = data.Length, pbData = inPtr };
        DATA_BLOB outBlob = default;
        try
        {
            Marshal.Copy(data, 0, inPtr, data.Length);
            if (!CryptUnprotectData(ref inBlob, 0, 0, 0, 0, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
                return string.Empty;

            byte[] plain = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
            if (outBlob.pbData != 0) LocalFree(outBlob.pbData);
        }
    }
}
