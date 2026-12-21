using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web;
using FoxyNotes.Domain.Common;

namespace FoxyNotes.CloudProviders.Auth;

internal sealed record OAuthCallbackResult(string Code, string State);

internal static class LoopbackOAuthListener
{
    public static int GetAvailableLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public static async Task<OAuthCallbackResult> WaitForCallbackAsync(
        string redirectUriPrefix,
        string expectedState,
        TimeSpan timeout,
        Func<Uri, Task> launchBrowser,
        Uri authorizeUri,
        CancellationToken ct)
    {
        var parsedRedirect = new Uri(redirectUriPrefix);
        using var listener = new TcpListener(IPAddress.Loopback, parsedRedirect.Port);
        listener.Start();

        await launchBrowser(authorizeUri).ConfigureAwait(false);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            while (true)
            {
                using TcpClient client = await listener.AcceptTcpClientAsync(timeoutCts.Token).ConfigureAwait(false);
                await using NetworkStream stream = client.GetStream();

                string? requestLine = await ReadHttpRequestLineAsync(stream, timeoutCts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine))
                {
                    continue;
                }

                // Expected format: GET /callback/?code=...&state=... HTTP/1.1
                string[] parts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    continue;
                }

                var requestUri = new Uri(new Uri($"http://127.0.0.1:{parsedRedirect.Port}"), parts[1]);
                if (!requestUri.AbsolutePath.StartsWith(parsedRedirect.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                {
                    await WriteHttpResponseAsync(stream, 404, "Not Found", "Rota não encontrada.", timeoutCts.Token).ConfigureAwait(false);
                    continue;
                }

                var queryParams = HttpUtility.ParseQueryString(requestUri.Query);
                string? error = queryParams["error"];
                string? state = queryParams["state"];
                string? code = queryParams["code"];

                if (!string.IsNullOrWhiteSpace(error))
                {
                    await WriteHttpResponseAsync(
                        stream,
                        400,
                        "Bad Request",
                        "Autorização cancelada ou recusada. Você pode fechar esta janela e tentar novamente no FoxyNotes.",
                        timeoutCts.Token).ConfigureAwait(false);
                    throw new DomainException($"Autenticação OAuth cancelada ou negada pelo provedor ({error}).");
                }

                if (string.IsNullOrWhiteSpace(code) || state is null || !string.Equals(state, expectedState, StringComparison.Ordinal))
                {
                    await WriteHttpResponseAsync(
                        stream,
                        400,
                        "Bad Request",
                        "Falha na validação de segurança OAuth (state inválido).",
                        timeoutCts.Token).ConfigureAwait(false);
                    throw new DomainException("Falha na validação de segurança (CSRF state) durante o login OAuth.");
                }

                await WriteHttpResponseAsync(
                    stream,
                    200,
                    "OK",
                    "Autenticação concluída com sucesso! Você pode fechar esta aba e retornar ao FoxyNotes.",
                    timeoutCts.Token).ConfigureAwait(false);

                return new OAuthCallbackResult(code, state);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new DomainException("Tempo limite excedido aguardando autorização no navegador.");
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task<string?> ReadHttpRequestLineAsync(NetworkStream stream, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        string? firstLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        while (!string.IsNullOrEmpty(await reader.ReadLineAsync(ct).ConfigureAwait(false)))
        {
            // Drain request headers cleanly before replying
        }

        return firstLine;
    }

    private static async Task WriteHttpResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reasonPhrase,
        string message,
        CancellationToken ct)
    {
        string safeMessage = WebUtility.HtmlEncode(message);
        string html = $"""
            <!DOCTYPE html>
            <html lang="pt-BR">
            <head><meta charset="utf-8"><title>FoxyNotes OAuth</title></head>
            <body style="font-family:system-ui,sans-serif;display:flex;justify-content:center;align-items:center;height:100vh;background:#f8fafc;color:#0f172a;">
              <div style="background:white;padding:32px;border-radius:12px;box-shadow:0 4px 20px rgba(0,0,0,0.08);max-width:460px;text-align:center;">
                <h2 style="margin-top:0;">FoxyNotes</h2>
                <p>{safeMessage}</p>
              </div>
            </body>
            </html>
            """;

        byte[] bodyBytes = Encoding.UTF8.GetBytes(html);
        string headers =
            $"HTTP/1.1 {statusCode} {reasonPhrase}\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Connection: close\r\n\r\n";

        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}
