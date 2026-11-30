using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Shipping.Partner.Integration.Infrastructure.Stores;

public sealed class WebhookWorker(DurableWebhookStore store, IConfiguration config, ILogger<WebhookWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            { Timeout = TimeSpan.FromSeconds(15) };
        while (!stoppingToken.IsCancellationRequested)
        {
            var delivery = store.Next();
            if (delivery is null) { await Task.Delay(1000, stoppingToken); continue; }
            var evt = store.GetAll().Single(e => e.Id == delivery.EventId);
            var success = false;
            try
            {
                // Only operator-configured destinations; require an explicit host allowlist.
                var uri = new Uri(delivery.Url);
                var prefix = $"Webhooks:Partners:{evt.PartnerId}";
                var host = config[$"{prefix}:AllowedHost"];
                var secret = config[$"{prefix}:Secret"];
                if (uri.Scheme != "https" || uri.Port != 443 || uri.UserInfo.Length != 0 ||
                    uri.HostNameType != UriHostNameType.Dns || !string.Equals(uri.IdnHost, host, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(delivery.Url, config[$"{prefix}:Url"], StringComparison.Ordinal) ||
                    string.IsNullOrEmpty(secret) || secret.Length < 32)
                    throw new InvalidOperationException("Webhook configuration rejected.");
                var payload = JsonSerializer.Serialize(evt, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
                var signature = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),
                    Encoding.UTF8.GetBytes(timestamp + "." + payload))).ToLowerInvariant();
                using var request = new HttpRequestMessage(HttpMethod.Post, uri);
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                request.Headers.Add("X-Webhook-Id", evt.Id.ToString());
                request.Headers.Add("X-Webhook-Timestamp", timestamp);
                request.Headers.Add("X-Webhook-Signature", "sha256=" + signature);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stoppingToken);
                success = response.IsSuccessStatusCode;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Webhook {EventId} attempt failed: {ErrorType}", evt.Id, ex.GetType().Name);
            }
            stoppingToken.ThrowIfCancellationRequested();
            store.Complete(delivery, success);
            logger.LogInformation("Webhook {EventId} attempt {Attempt}: {Success}", evt.Id, delivery.Attempts + 1, success);
        }
    }
}
