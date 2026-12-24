using System.Net;
using System.Text;
using FoxyNotes.Application.Models;
using FoxyNotes.Infrastructure.Updates;

namespace FoxyNotes.UpdateServer;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            PrintUsage();
            return 0;
        }

        string mode = args[0];
        Dictionary<string, string> opts = ParseOptions(args.Skip(1));

        if (string.Equals(mode, "generate", StringComparison.OrdinalIgnoreCase))
        {
            return await RunGenerateAsync(opts);
        }

        if (string.Equals(mode, "serve", StringComparison.OrdinalIgnoreCase))
        {
            return await RunServeAsync(opts);
        }

        Console.Error.WriteLine($"Comando desconhecido: {mode}");
        PrintUsage();
        return 1;
    }

    private static async Task<int> RunGenerateAsync(Dictionary<string, string> opts)
    {
        if (!opts.TryGetValue("--dir", out string? dir) ||
            !opts.TryGetValue("--version", out string? version) ||
            !opts.TryGetValue("--base-url", out string? baseUrl))
        {
            Console.Error.WriteLine("Uso: generate --dir <pasta> --version <x.y.z> --base-url <url> [--notes <texto>]");
            return 1;
        }

        string notes = opts.GetValueOrDefault("--notes") ?? $"Versão {version} do FoxyNotes com melhorias e correções.";
        string channel = opts.GetValueOrDefault("--channel") ?? "stable";
        string? playUrl = opts.GetValueOrDefault("--play-url");
        bool directUrls = opts.ContainsKey("--direct-urls");

        string effectiveBase = directUrls
            ? baseUrl.TrimEnd('/')
            : $"{baseUrl.TrimEnd('/')}/packages";

        UpdateManifestDocument doc = await UpdateManifestBuilder.BuildFromDirectoryAsync(
            dir,
            version,
            effectiveBase,
            notes,
            DateTimeOffset.UtcNow,
            channel,
            playUrl);

        string outPath = Path.Combine(dir, "manifest.json");
        await File.WriteAllTextAsync(
            outPath,
            UpdateManifestBuilder.SerializeManifest(doc),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Console.WriteLine($"Manifesto gerado com {doc.Packages.Count} pacote(s): {outPath}");
        return 0;
    }

    private static async Task<int> RunServeAsync(Dictionary<string, string> opts)
    {
        string dir = opts.GetValueOrDefault("--dir") ?? Directory.GetCurrentDirectory();
        string fullDir = Path.GetFullPath(dir);
        int port = int.TryParse(opts.GetValueOrDefault("--port"), out int p) ? p : 8787;
        string prefix = $"http://127.0.0.1:{port}/";

        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();

        Console.WriteLine($"Servidor de versões FoxyNotes ativo em {prefix} (raiz: {fullDir})");
        Console.WriteLine($"Endpoint do manifesto: {prefix}manifest.json");

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        while (!cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            _ = HandleRequestAsync(ctx, fullDir);
        }

        return 0;
    }

    private static async Task HandleRequestAsync(HttpListenerContext ctx, string rootDir)
    {
        try
        {
            string rawPath = ctx.Request.Url?.AbsolutePath ?? "/";
            if (string.Equals(rawPath, "/manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                string manifestPath = Path.Combine(rootDir, "manifest.json");
                await ServeFileAsync(ctx.Response, manifestPath, "application/json; charset=utf-8");
                return;
            }

            if (rawPath.StartsWith("/packages/", StringComparison.OrdinalIgnoreCase))
            {
                string requestedName = Path.GetFileName(Uri.UnescapeDataString(rawPath["/packages/".Length..]));
                string candidate = Path.GetFullPath(Path.Combine(rootDir, requestedName));
                if (!candidate.StartsWith(rootDir + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(requestedName))
                {
                    ctx.Response.StatusCode = 403;
                    ctx.Response.Close();
                    return;
                }

                await ServeFileAsync(ctx.Response, candidate, "application/octet-stream");
                return;
            }

            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
        }
        catch
        {
            try
            {
                ctx.Response.StatusCode = 500;
                ctx.Response.Close();
            }
            catch
            {
            }
        }
    }

    private static async Task ServeFileAsync(HttpListenerResponse response, string filePath, string contentType)
    {
        if (!File.Exists(filePath))
        {
            response.StatusCode = 404;
            response.Close();
            return;
        }

        response.StatusCode = 200;
        response.ContentType = contentType;
        response.ContentLength64 = new FileInfo(filePath).Length;

        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        await fs.CopyToAsync(response.OutputStream);
        response.Close();
    }

    private static Dictionary<string, string> ParseOptions(IEnumerable<string> args)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using IEnumerator<string> e = args.GetEnumerator();
        while (e.MoveNext())
        {
            string? key = e.Current;
            if (string.IsNullOrEmpty(key) || !key.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(key, "--direct-urls", StringComparison.OrdinalIgnoreCase))
            {
                dict[key] = "true";
                continue;
            }

            if (e.MoveNext())
            {
                dict[key] = e.Current ?? string.Empty;
            }
        }
        return dict;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("FoxyNotes.UpdateServer — Gerador e Servidor de Manifestos de Versão");
        Console.WriteLine("  generate --dir <pasta> --version <x.y.z> --base-url <url> [--notes <texto>]");
        Console.WriteLine("  serve    --dir <pasta> [--port 8787]");
    }
}
