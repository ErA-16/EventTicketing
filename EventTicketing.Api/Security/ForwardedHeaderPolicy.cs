using Microsoft.AspNetCore.HttpOverrides;
using System.Net;

namespace EventTicketing.Api.Security
{
    public sealed class ForwardedHeadersSettings
    {
        public const string SectionName = "ForwardedHeaders";

        public bool TrustAll { get; set; }
        public int ForwardLimit { get; set; } = 1;
        public string? KnownProxies { get; set; }
        public string? KnownIPNetworks { get; set; }
    }

    public static class ForwardedHeaderPolicy
    {
        public static ForwardedHeadersOptions Build(ForwardedHeadersSettings settings, bool isDevelopment)
        {
            if (settings.ForwardLimit < 1 || settings.ForwardLimit > 10)
            {
                throw new InvalidOperationException("ForwardedHeaders:ForwardLimit must be between 1 and 10.");
            }

            if (!isDevelopment && settings.TrustAll)
            {
                throw new InvalidOperationException(
                    "ForwardedHeaders:TrustAll is not allowed in Production; configure ForwardedHeaders:KnownProxies or ForwardedHeaders:KnownIPNetworks.");
            }

            var options = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                ForwardLimit = settings.ForwardLimit
            };

            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();

            var proxies = SplitValues(settings.KnownProxies);
            var networks = SplitValues(settings.KnownIPNetworks);

            foreach (var proxy in proxies)
            {
                if (!IPAddress.TryParse(proxy, out var ip))
                {
                    throw new InvalidOperationException($"ForwardedHeaders:KnownProxies contains an invalid IP address: '{proxy}'.");
                }

                options.KnownProxies.Add(ip);
            }

            foreach (var network in networks)
            {
                if (!System.Net.IPNetwork.TryParse(network, out var ipNetwork))
                {
                    throw new InvalidOperationException($"ForwardedHeaders:KnownIPNetworks contains an invalid CIDR: '{network}'.");
                }

                options.KnownIPNetworks.Add(ipNetwork);
            }

            if (options.KnownProxies.Count > 0 || options.KnownIPNetworks.Count > 0)
            {
                return options;
            }

            if (isDevelopment)
            {
                return options;
            }

            throw new InvalidOperationException(
                "ForwardedHeaders:KnownProxies or ForwardedHeaders:KnownIPNetworks must be configured in Production.");
        }

        private static IEnumerable<string> SplitValues(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();

            return value
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(entry => !string.IsNullOrWhiteSpace(entry));
        }
    }
}
