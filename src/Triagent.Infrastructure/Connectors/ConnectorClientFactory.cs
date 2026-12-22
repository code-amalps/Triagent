using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Triagent.Application.Connectors;

namespace Triagent.Infrastructure.Connectors;

public static class ConnectorServiceCollectionExtensions
{
    public static IServiceCollection AddTriagentConnector(this IServiceCollection services, ConnectorOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Name);
        ArgumentNullException.ThrowIfNull(options.BaseAddress);
        if (!options.BaseAddress.IsAbsoluteUri || (options.BaseAddress.Scheme != Uri.UriSchemeHttp && options.BaseAddress.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("Connector base addresses must use HTTP or HTTPS.", nameof(options));
        if (!string.IsNullOrEmpty(options.BaseAddress.UserInfo)) throw new ArgumentException("Connector base addresses cannot include user information.", nameof(options));
        if (options.Timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "Connector timeout must be positive.");
        if (options.MaxRetries is < 0 or > 5) throw new ArgumentOutOfRangeException(nameof(options), "Connector retries must be between 0 and 5.");
        if (options.BaseAddress.AbsolutePath != "/" || !string.IsNullOrEmpty(options.BaseAddress.Query) || !string.IsNullOrEmpty(options.BaseAddress.Fragment))
            throw new ArgumentException("Connector base addresses may contain only an origin and optional trailing slash.", nameof(options));

        services.AddSingleton(options);
        services.TryAddSingleton<IConnectorDnsResolver, SystemConnectorDnsResolver>();
        services.TryAddSingleton<ConnectorAddressGuard>();
        services.TryAddSingleton<IConnectorFactory, ConnectorClientFactory>();
        return services;
    }
}

public sealed class ConnectorClientFactory : IConnectorFactory
{
    private readonly IReadOnlyDictionary<string, ConnectorHttpClient> _clients;
    private readonly ConnectorAddressGuard _addressGuard;

    public ConnectorClientFactory(IEnumerable<ConnectorOptions> options, ConnectorAddressGuard addressGuard)
    {
        _addressGuard = addressGuard;
        _clients = options.ToDictionary(x => x.Name, x => new ConnectorHttpClient(x, CreateClient(x), addressGuard), StringComparer.OrdinalIgnoreCase);
    }

    public IConnector Create(string name)
    {
        if (!_clients.TryGetValue(name, out var client)) throw new KeyNotFoundException($"Connector '{name}' is not configured.");
        return client;
    }

    public IConnector Create(string name, Uri baseAddress, TimeSpan timeout, bool allowPrivateNetworks = false, int maxRetries = 0)
    {
        var options = new ConnectorOptions(name, baseAddress, timeout, allowPrivateNetworks, maxRetries);
        Validate(options);
        return new ConnectorHttpClient(options, CreateClient(options), _addressGuard);
    }

    public void Dispose()
    {
        foreach (var connector in _clients.Values) connector.Dispose();
    }

    private static void Validate(ConnectorOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Name);
        ArgumentNullException.ThrowIfNull(options.BaseAddress);
        if (!options.BaseAddress.IsAbsoluteUri || (options.BaseAddress.Scheme != Uri.UriSchemeHttp && options.BaseAddress.Scheme != Uri.UriSchemeHttps) || !string.IsNullOrEmpty(options.BaseAddress.UserInfo))
            throw new ArgumentException("Connector base address must be an HTTP(S) origin without user information.", nameof(options));
        if (options.Timeout <= TimeSpan.Zero || options.MaxRetries is < 0 or > 5)
            throw new ArgumentOutOfRangeException(nameof(options), "Connector timeout and retry bounds are invalid.");
    }

    private static HttpClient CreateClient(ConnectorOptions options) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = options.Timeout,
        ConnectCallback = async (context, cancellationToken) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
            if (addresses.Length == 0 || (!options.AllowPrivateNetworks && addresses.Any(ConnectorAddressGuard.IsNonPublicAddress)))
                throw new HttpRequestException("Connector DNS resolved to a blocked address.");
            Exception? lastError = null;
            foreach (var address in addresses)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (Exception exception) when (exception is SocketException or OperationCanceledException)
                {
                    socket.Dispose(); lastError = exception;
                    if (exception is OperationCanceledException) throw;
                }
            }
            throw new HttpRequestException("Connector connection failed for all resolved addresses.", lastError);
        }
    }) { Timeout = Timeout.InfiniteTimeSpan };
}

public sealed class ConnectorHttpClient(ConnectorOptions options, HttpClient client, ConnectorAddressGuard addressGuard) : IConnector
{
    public string Name => options.Name;
    public void Dispose() => client.Dispose();

    public async Task<HttpResponseMessage> SendAsync(ConnectorRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.RelativePath) || request.RelativePath.StartsWith("//", StringComparison.Ordinal) || Uri.TryCreate(request.RelativePath, UriKind.Absolute, out _))
            throw new ArgumentException("Connector request path must be relative to its configured base address.", nameof(request));
        var address = new Uri(options.BaseAddress, request.RelativePath);
        var baseOrigin = options.BaseAddress.GetLeftPart(UriPartial.Authority);
        if (!string.Equals(address.GetLeftPart(UriPartial.Authority), baseOrigin, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Connector request cannot change the configured origin.");
        await addressGuard.ValidateAsync(address, options.AllowPrivateNetworks, cancellationToken);

        var retryAllowed = request.Method == HttpMethod.Get || (request.Headers?.Keys.Any(x => string.Equals(x, "Idempotency-Key", StringComparison.OrdinalIgnoreCase)) ?? false);
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.Timeout);
            using var message = CreateMessage(request, address);
            HttpResponseMessage response;
            try { response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new TimeoutException($"Connector '{Name}' exceeded its {options.Timeout.TotalMilliseconds:0} ms timeout."); }
            catch (HttpRequestException) when (retryAllowed && attempt < options.MaxRetries)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100 * (1 << attempt)), cancellationToken); continue;
            }

            if (retryAllowed && attempt < options.MaxRetries && IsTransient(response.StatusCode))
            {
                response.Dispose();
                await Task.Delay(TimeSpan.FromMilliseconds(100 * (1 << attempt)), cancellationToken); continue;
            }
            return response;
        }
    }

    private static HttpRequestMessage CreateMessage(ConnectorRequest request, Uri address)
    {
        var message = new HttpRequestMessage(request.Method, address);
        if (!request.Content.IsEmpty)
        {
            message.Content = new ByteArrayContent(request.Content.ToArray());
            if (request.ContentType is not null) message.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(request.ContentType);
        }
        if (request.Headers is not null)
            foreach (var (name, value) in request.Headers)
                if (!message.Headers.TryAddWithoutValidation(name, value)) message.Content?.Headers.TryAddWithoutValidation(name, value);
        return message;
    }

    private static bool IsTransient(HttpStatusCode status) => status is HttpStatusCode.RequestTimeout or (HttpStatusCode)429 || (int)status >= 500;
}
