using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;

namespace FoxyNotes.Infrastructure.Updates;

internal sealed record PackageVerificationReport(
    string Sha256Hex,
    SignatureVerificationStatus SignatureStatus,
    string SignatureSummary);

internal static partial class PackageIntegrityAndSignatureVerifier
{
    public static async Task<PackageVerificationReport> VerifyDownloadedPackageAsync(
        string filePath,
        UpdatePackageAsset asset,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(asset.Sha256) || asset.Sha256.Trim().Length != 64)
        {
            throw new DomainException("O manifesto da atualização não contém um hash SHA-256 válido.");
        }

        string actualSha = await ComputeFileSha256HexAsync(filePath, ct).ConfigureAwait(false);
        if (!string.Equals(actualSha, asset.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Falha na verificação SHA-256 do pacote '{asset.FileName}'. Esperado '{asset.Sha256}', obtido '{actualSha}'.");
        }

        await ValidateFormatMagicHeaderAsync(filePath, asset.PackageFormat, ct).ConfigureAwait(false);

        (SignatureVerificationStatus sigStatus, string sigSummary) = EvaluatePlatformSignature(filePath, asset);

        if (sigStatus == SignatureVerificationStatus.InvalidOrUntrusted)
        {
            throw new DomainException($"Assinatura digital inválida ou não confiável em '{asset.FileName}'.");
        }

        if (asset.SignatureRequired && sigStatus != SignatureVerificationStatus.VerifiedTrusted)
        {
            throw new DomainException(
                $"O pacote '{asset.FileName}' exige assinatura digital confiável ({sigSummary}).");
        }

        return new PackageVerificationReport(actualSha, sigStatus, sigSummary);
    }

    public static async Task<string> ComputeFileSha256HexAsync(string filePath, CancellationToken ct)
    {
        await using var stream = new FileStream(
            filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static async Task ValidateFormatMagicHeaderAsync(
        string filePath,
        UpdatePackageFormat format,
        CancellationToken ct)
    {
        if (format == UpdatePackageFormat.GooglePlayStore)
        {
            return;
        }

        byte[] header = new byte[8];
        await using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            int read = await fs.ReadAsync(header, ct).ConfigureAwait(false);
            if (read < 4)
            {
                throw new InvalidDataException("Arquivo de atualização truncado ou inválido.");
            }
        }

        switch (format)
        {
            case UpdatePackageFormat.WindowsInstallerExe:
                // PE executable ("MZ")
                if (header[0] != 0x4D || header[1] != 0x5A)
                {
                    throw new InvalidDataException("Instalador Windows (.exe) com cabeçalho inválido.");
                }
                break;

            case UpdatePackageFormat.WindowsMsi:
                // OLE Compound Document signature
                if (!(header[0] == 0xD0 && header[1] == 0xCF && header[2] == 0x11 && header[3] == 0xE0))
                {
                    throw new InvalidDataException("Pacote Windows Installer (.msi) com cabeçalho inválido.");
                }
                break;

            case UpdatePackageFormat.WindowsMsix:
                // OPC/ZIP ("PK\x03\x04")
                if (!(header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04))
                {
                    throw new InvalidDataException("Pacote MSIX com cabeçalho inválido.");
                }
                break;

            case UpdatePackageFormat.LinuxAppImage:
                // ELF binary ("\x7FELF")
                if (!(header[0] == 0x7F && header[1] == 0x45 && header[2] == 0x4C && header[3] == 0x46))
                {
                    throw new InvalidDataException("Pacote Linux AppImage com cabeçalho ELF inválido.");
                }
                break;

            case UpdatePackageFormat.AndroidApk:
                if (!(header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04))
                {
                    throw new InvalidDataException("Pacote Android APK com cabeçalho ZIP inválido.");
                }

                using (ZipArchive zip = ZipFile.OpenRead(filePath))
                {
                    if (zip.GetEntry("AndroidManifest.xml") is null)
                    {
                        throw new InvalidDataException("Arquivo APK inválido: AndroidManifest.xml ausente.");
                    }
                }
                break;
        }
    }

    private static (SignatureVerificationStatus Status, string Summary) EvaluatePlatformSignature(
        string filePath,
        UpdatePackageAsset asset)
    {
        if (OperatingSystem.IsWindows() &&
            asset.PackageFormat is UpdatePackageFormat.WindowsInstallerExe or UpdatePackageFormat.WindowsMsi or UpdatePackageFormat.WindowsMsix)
        {
            return VerifyWindowsAuthenticode(filePath);
        }

        return (
            SignatureVerificationStatus.NotApplicable,
            $"Integridade verificada via SHA-256 ({asset.PackageFormat})");
    }

    [SupportedOSPlatform("windows")]
    private static (SignatureVerificationStatus Status, string Summary) VerifyWindowsAuthenticode(string filePath)
    {
        const uint wtdUiNone = 2;
        const uint wtdRevokeNone = 0;
        const uint wtdChoiceFile = 1;
        const uint wtdStateActionIgnore = 0;
        const int trustENoSignature = unchecked((int)0x800B0100);

        Guid actionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        nint filePtr = Marshal.StringToCoTaskMemUni(filePath);
        nint fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());

        try
        {
            var fileInfo = new WinTrustFileInfo
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePathPtr = filePtr,
                FileHandle = nint.Zero,
                KnownSubjectPtr = nint.Zero
            };
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, fDeleteOld: false);

            var trustData = new WinTrustData
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
                UIChoice = wtdUiNone,
                RevocationChecks = wtdRevokeNone,
                UnionChoice = wtdChoiceFile,
                FileOrCatalogOrBlobPtr = fileInfoPtr,
                StateAction = wtdStateActionIgnore
            };

            int result = WinVerifyTrust(nint.Zero, ref actionGenericVerifyV2, ref trustData);
            return result switch
            {
                0 => (SignatureVerificationStatus.VerifiedTrusted, "Assinatura digital Authenticode confiável verificada"),
                trustENoSignature => (SignatureVerificationStatus.UnsignedOrUnverified, "Verificado por SHA-256 (binário sem assinatura Authenticode)"),
                _ => (SignatureVerificationStatus.InvalidOrUntrusted, $"Falha na verificação Authenticode (0x{result:X8})")
            };
        }
        finally
        {
            Marshal.FreeCoTaskMem(fileInfoPtr);
            Marshal.FreeCoTaskMem(filePtr);
        }
    }

    [LibraryImport("wintrust.dll", SetLastError = true)]
    private static partial int WinVerifyTrust(
        nint hwnd,
        ref Guid pgActionId,
        ref WinTrustData pWvtData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint StructSize;
        public nint FilePathPtr;
        public nint FileHandle;
        public nint KnownSubjectPtr;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint StructSize;
        public nint PolicyCallbackData;
        public nint SipClientData;
        public uint UIChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public nint FileOrCatalogOrBlobPtr;
        public uint StateAction;
        public nint StateData;
        public nint UrlReferencePtr;
        public uint ProvFlags;
        public uint UiContext;
        public nint SignatureSettings;
    }
}
