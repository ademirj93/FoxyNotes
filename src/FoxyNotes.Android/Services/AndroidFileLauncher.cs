using Android.Content;
using Android.Webkit;
using AndroidX.Core.Content;
using FoxyNotes.Domain.Common;
using FoxyNotes.UI.Services;
using AndroidApp = Android.App.Application;
using AndroidNetUri = Android.Net.Uri;
using AndroidSettings = Android.Provider.Settings;
using JavaFile = Java.IO.File;

namespace FoxyNotes.Android.Services;

public sealed class AndroidFileLauncher : IFileLauncher
{
    public Task<bool> OpenLocalFileAsync(string localFilePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(localFilePath) || !File.Exists(localFilePath))
        {
            return Task.FromResult(false);
        }

        Context context = AndroidApp.Context;
        bool isApk = localFilePath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase);

        if (isApk && OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            bool canInstall = context.PackageManager?.CanRequestPackageInstalls() ?? true;
            if (!canInstall)
            {
                using var permIntent = new Intent(
                    AndroidSettings.ActionManageUnknownAppSources,
                    AndroidNetUri.Parse($"package:{context.PackageName}"));
                permIntent.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(permIntent);

                throw new DomainException(
                    "Permita 'Instalar apps desconhecidos' para o FoxyNotes na tela do Android que acabou de abrir e toque novamente em 'Instalar atualização'.");
            }
        }

        string shareablePath = EnsureFileProviderAccessiblePath(context, localFilePath, isApk);
        string authority = $"{context.PackageName}.fileprovider";
        using var javaFile = new JavaFile(shareablePath);
        AndroidNetUri? contentUri = FileProvider.GetUriForFile(context, authority, javaFile);
        if (contentUri is null)
        {
            return Task.FromResult(false);
        }

        string mimeType = isApk
            ? "application/vnd.android.package-archive"
            : ResolveMimeType(shareablePath);

        using var viewIntent = new Intent(Intent.ActionView);
        viewIntent.SetDataAndType(contentUri, mimeType);
        viewIntent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);

        if (isApk)
        {
            context.StartActivity(viewIntent);
        }
        else
        {
            Intent chooser = Intent.CreateChooser(viewIntent, "Abrir arquivo com")!;
            chooser.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(chooser);
        }

        return Task.FromResult(true);
    }

    private static string EnsureFileProviderAccessiblePath(Context context, string sourcePath, bool isApk)
    {
        string? filesDir = context.FilesDir?.AbsolutePath;
        string? cacheDir = context.CacheDir?.AbsolutePath;

        if (!string.IsNullOrWhiteSpace(filesDir))
        {
            string expectedDataPrefix = Path.GetFullPath(Path.Combine(filesDir, "FoxyNotes")) + Path.DirectorySeparatorChar;
            string fullSource = Path.GetFullPath(sourcePath);
            if (fullSource.StartsWith(expectedDataPrefix, StringComparison.Ordinal))
            {
                return fullSource;
            }
        }

        if (!string.IsNullOrWhiteSpace(cacheDir))
        {
            string expectedCachePrefix = Path.GetFullPath(cacheDir) + Path.DirectorySeparatorChar;
            string fullSource = Path.GetFullPath(sourcePath);
            if (fullSource.StartsWith(expectedCachePrefix, StringComparison.Ordinal))
            {
                return fullSource;
            }
        }

        string targetRoot = !string.IsNullOrWhiteSpace(filesDir)
            ? Path.Combine(filesDir, "FoxyNotes", isApk ? Path.Combine("updates", "staging") : "shared")
            : (cacheDir ?? Path.GetTempPath());
        Directory.CreateDirectory(targetRoot);

        string destPath = Path.Combine(targetRoot, Path.GetFileName(sourcePath));
        if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destPath), StringComparison.Ordinal))
        {
            File.Copy(sourcePath, destPath, overwrite: true);
        }

        return destPath;
    }

    private static string ResolveMimeType(string filePath)
    {
        string ext = Path.GetExtension(filePath).TrimStart('.').ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(ext))
        {
            string? resolved = MimeTypeMap.Singleton?.GetMimeTypeFromExtension(ext);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                return resolved;
            }
        }

        return ext switch
        {
            "pdf" => "application/pdf",
            "txt" => "text/plain",
            "png" => "image/png",
            "jpg" or "jpeg" => "image/jpeg",
            "webp" => "image/webp",
            "zip" => "application/zip",
            _ => "*/*"
        };
    }
}
