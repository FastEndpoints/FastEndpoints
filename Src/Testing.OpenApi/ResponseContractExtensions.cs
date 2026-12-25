using System.Net;
using System.Runtime.CompilerServices;
using static FastEndpoints.Testing.ResponseContractFailure;

namespace FastEndpoints.Testing;

/// <summary>Opt-in OpenAPI response checks for in-process application fixtures.</summary>
public static class ResponseContractExtensions
{
    const string DefaultDocumentPath = "/openapi/v1.json";
    const string DefaultPathBase = "/";
    const int DefaultMaxDocumentBytes = 8 * 1024 * 1024;
    const int DefaultMaxResponseBytes = 1024 * 1024;

    static readonly ConditionalWeakTable<BaseFixture, object> _installed = new();

    /// <summary>
    /// Load a contract and replace the unused default client once, at the start of SetupAsync.
    /// Configure headers and log in afterwards. Use LoadResponseContractAsync for customized clients.
    /// </summary>
    public static async ValueTask<ResponseContract> EnableResponseContractValidationAsync<TProgram>(
        this AppFixture<TProgram> fixture,
        string documentPath = DefaultDocumentPath,
        CancellationToken cancellationToken = default,
        string pathBase = DefaultPathBase,
        int maxDocumentBytes = DefaultMaxDocumentBytes,
        int maxResponseBytes = DefaultMaxResponseBytes) where TProgram : class
    {
        RequireServer(fixture);
        if (!_installed.TryAdd(fixture, new()))
            throw new ResponseContractException(Setup, "Response validation is already enabled or being installed on this fixture.");

        HttpClient? candidate = null;
        try
        {
            var original = fixture.Client;
            CheckDefault(original);
            var contract = await fixture.LoadResponseContractAsync(documentPath, cancellationToken, pathBase, maxDocumentBytes, maxResponseBytes);
            candidate = fixture.CreateClient(contract.CreateClientOptions());
            cancellationToken.ThrowIfCancellationRequested();
            CheckDefault(original);
            if (!ReferenceEquals(fixture.Client, original))
                throw new ResponseContractException(Setup, "The fixture client changed during setup.");

            fixture.Client = candidate;
            original.Dispose();

            return contract;
        }
        catch
        {
            candidate?.Dispose();
            _installed.Remove(fixture);

            throw;
        }
    }

    /// <summary>
    /// Fetch a same-origin OpenAPI 3.1 or 3.2 JSON document without changing Client.
    /// Pass the returned contract's fresh CreateClientOptions() to each validating CreateClient call.
    /// The path base is the deployment prefix omitted from the published paths.
    /// </summary>
    public static async ValueTask<ResponseContract> LoadResponseContractAsync<TProgram>(
        this AppFixture<TProgram> fixture,
        string documentPath = DefaultDocumentPath,
        CancellationToken cancellationToken = default,
        string pathBase = DefaultPathBase,
        int maxDocumentBytes = DefaultMaxDocumentBytes,
        int maxResponseBytes = DefaultMaxResponseBytes) where TProgram : class
    {
        RequireServer(fixture);
        cancellationToken.ThrowIfCancellationRequested();
        if (!LocalPath(documentPath) || !LocalPath(pathBase) || pathBase.Contains('?') || maxDocumentBytes < 1 || maxResponseBytes < 1)
            throw new ResponseContractException(Setup, "Use a local document path and path base starting with a single slash and positive byte limits.");

        using var client = fixture.CreateClient(new ClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        using var deadline = ResponseBody.CreateReadDeadline(cancellationToken);
        try
        {
            using var response = await client.GetAsync(documentPath, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode || !ResponseMedia.IsJson(ResponseMedia.ContentType(response.Content.Headers)) ||
                response.Content.Headers.ContentEncoding.Count > 0)
                throw new ResponseContractException(Setup, $"Expected a successful OpenAPI JSON response (HTTP {(int)response.StatusCode}). Check the test mapping, authorization and redirects.");

            var bytes = await ResponseBody.BufferAsync(response, maxDocumentBytes, deadline.Token);
            cancellationToken.ThrowIfCancellationRequested();
            var label = Path.GetFileNameWithoutExtension(documentPath.Split('?')[0]);
            var contract = new ResponseContract(client.BaseAddress!, label, pathBase, maxResponseBytes, bytes);
            cancellationToken.ThrowIfCancellationRequested();

            return contract;
        }
        catch (OperationCanceledException) when (ResponseBody.ReadTimedOut(deadline, cancellationToken))
        {
            throw ResponseBody.ReadTimeout("OpenAPI document");
        }
    }

    static bool LocalPath(string path)
        => path is ['/', ..] and not ['/', '/', ..] && !path.Contains('\\') && !path.Contains('#') && !path.Any(char.IsControl);

    static void RequireServer<TProgram>(AppFixture<TProgram> fixture) where TProgram : class
    {
        try
        {
            _ = fixture.Server;
        }
        catch (InvalidOperationException)
        {
            throw new ResponseContractException(Setup, "Call from SetupAsync on an in-process WebApplicationFactory fixture. Native mode is unsupported.");
        }
    }

    static void CheckDefault(HttpClient client)
    {
        if (client is not null && client.BaseAddress == new Uri("http://localhost") && client.Timeout == TimeSpan.FromSeconds(100) &&
            !client.DefaultRequestHeaders.Any() && client.DefaultRequestVersion == HttpVersion.Version11 &&
            client.DefaultVersionPolicy == HttpVersionPolicy.RequestVersionOrLower && client.MaxResponseContentBufferSize == int.MaxValue)
        {
            try
            {
                // HttpClient rejects configuration changes once the first request has started.
                client.Timeout = client.Timeout;

                return;
            }
            catch (InvalidOperationException) { }
        }

        throw new ResponseContractException(Setup, "Enable validation before using or configuring Client, or use LoadResponseContractAsync instead.");
    }
}