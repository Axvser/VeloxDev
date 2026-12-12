using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace VeloxDev.Cli;

/// <summary>The Authenticode verdict for one file.</summary>
internal sealed record AuthenticodeResult(
    bool Verified,
    string? Thumbprint,
    string? Sha256Thumbprint,
    string? Error);

/// <summary>
/// Validates a file's Authenticode signature and reads the signer certificate through <c>WinVerifyTrust</c>, so the
/// embedded signature and its trust chain are checked without depending on a signing tool being installed.
/// <para>
/// The image hashes are computed by the platform verifier; only files whose signature chains to a trusted root are
/// accepted. Revocation checks and UI are disabled so verification stays deterministic in a headless host.
/// </para>
/// </summary>
internal static class AuthenticodeVerifier
{
    private static readonly Guid ActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>Verifies <paramref name="path"/>; never throws for an unsigned or untrusted file.</summary>
    public static AuthenticodeResult Verify(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new AuthenticodeResult(
                false, null, null, "Authenticode verification is only available on Windows.");
        }

        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            return new AuthenticodeResult(false, null, null, $"the file does not exist: {full}");

        var pathPointer = Marshal.StringToCoTaskMemUni(full);
        var fileInfoPointer = IntPtr.Zero;
        var dataPointer = IntPtr.Zero;
        try
        {
            var fileInfo = new WinTrustFileInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                pcwszFilePath = pathPointer,
            };
            fileInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, fileInfoPointer, fDeleteOld: false);

            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = WtdRevokeNone,
                dwUnionChoice = WtdChoiceFile,
                pFile = fileInfoPointer,
                dwStateAction = WtdStateActionVerify,
            };
            dataPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustData>());
            Marshal.StructureToPtr(data, dataPointer, fDeleteOld: false);

            var action = ActionGenericVerifyV2;
            var status = WinVerifyTrust(IntPtr.Zero, in action, dataPointer);

            // The state handle WinVerifyTrust opened must be closed even when the file is rejected.
            var close = Marshal.PtrToStructure<WinTrustData>(dataPointer);
            close.dwStateAction = WtdStateActionClose;
            Marshal.StructureToPtr(close, dataPointer, fDeleteOld: false);
            _ = WinVerifyTrust(IntPtr.Zero, in action, dataPointer);

            if (status != 0)
                return new AuthenticodeResult(false, null, null, Describe(status));

            try
            {
                using var certificate = LoadSignerCertificate(full);
                var thumbprint = certificate.GetCertHashString();
                var sha256Thumbprint = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
                return new AuthenticodeResult(true, thumbprint, sha256Thumbprint, null);
            }
            catch (Exception ex)
            {
                return new AuthenticodeResult(
                    false, null, null, "the signature was accepted but its signer certificate could not be read: "
                                       + ex.Message);
            }
        }
        finally
        {
            if (dataPointer != IntPtr.Zero) Marshal.FreeHGlobal(dataPointer);
            if (fileInfoPointer != IntPtr.Zero) Marshal.FreeHGlobal(fileInfoPointer);
            Marshal.FreeCoTaskMem(pathPointer);
        }
    }

    /// <summary>
    /// Reads the Authenticode signer certificate from a signed PE. <see cref="X509CertificateLoader"/> has no
    /// signed-file overload; the obsolete API is still the supported way to read a PE's signer.
    /// </summary>
    private static X509Certificate LoadSignerCertificate(string path)
    {
#pragma warning disable SYSLIB0057 // no X509CertificateLoader equivalent for Authenticode signers
        return X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
    }

    private static string Describe(uint status) => status switch
    {
        0x800B0100 => "the file has no Authenticode signature",
        0x800B0101 => "the signature is not valid in the current time period",
        0x800B0109 => "the signing certificate chains to an untrusted root",
        0x800B010A => "the signing certificate chain could not be built",
        0x800B0111 => "the signature is not trusted by the system policy",
        0x80096010 => "the signature digest algorithm is unsupported",
        _ => $"WinVerifyTrust returned 0x{status:X8}",
    };

    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, in Guid actionId, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    // WINTRUST_DATA is a fixed-layout struct whose pFile member is the WINTRUST_FILE_INFO* union arm. Keeping the
    // union pointer as IntPtr is what makes the layout correct on 64-bit Windows.
    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }
}
