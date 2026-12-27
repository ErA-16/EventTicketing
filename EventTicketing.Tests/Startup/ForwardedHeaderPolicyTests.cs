using EventTicketing.Api.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using System;
using System.Net;
using System.Threading.Tasks;

namespace EventTicketing.Tests.Startup
{
    public sealed class ForwardedHeaderPolicyTests
    {
        [Fact]
        public void Build_DevelopmentWithoutAllowlist_TrustsAll()
        {
            var options = ForwardedHeaderPolicy.Build(new ForwardedHeadersSettings(), isDevelopment: true);

            Assert.Empty(options.KnownProxies);
            Assert.Empty(options.KnownIPNetworks);
            Assert.Equal(1, options.ForwardLimit);
            Assert.Equal(
                Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor
                    | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto,
                options.ForwardedHeaders);
        }

        [Fact]
        public void Build_ProductionWithoutAllowlistOrTrustAll_Fails()
        {
            Assert.Throws<InvalidOperationException>(
                () => ForwardedHeaderPolicy.Build(new ForwardedHeadersSettings(), isDevelopment: false));
        }

        [Fact]
        public void Build_ProductionWithTrustAll_Throws()
        {
            Assert.Throws<InvalidOperationException>(
                () => ForwardedHeaderPolicy.Build(
                    new ForwardedHeadersSettings { TrustAll = true },
                    isDevelopment: false));
        }

        [Fact]
        public void Build_ProductionWithTrustAllAndAllowlist_Throws()
        {
            Assert.Throws<InvalidOperationException>(
                () => ForwardedHeaderPolicy.Build(
                    new ForwardedHeadersSettings
                    {
                        TrustAll = true,
                        KnownProxies = "127.0.0.1"
                    },
                    isDevelopment: false));
        }

        [Fact]
        public void Build_ProductionWithAllowlist_ParsesProxiesAndNetworks()
        {
            var options = ForwardedHeaderPolicy.Build(
                new ForwardedHeadersSettings
                {
                    KnownProxies = "10.0.0.5, 10.0.0.6",
                    KnownIPNetworks = "10.207.0.0/16",
                    ForwardLimit = 3
                },
                isDevelopment: false);

            Assert.Equal(2, options.KnownProxies.Count);
            Assert.Single(options.KnownIPNetworks);
            Assert.Equal(3, options.ForwardLimit);
        }

        [Fact]
        public async Task Allowlist_AcceptsTrustedProxyAndIgnoresUntrustedSpoof()
        {
            var options = ForwardedHeaderPolicy.Build(
                new ForwardedHeadersSettings { KnownProxies = "10.0.0.5" },
                isDevelopment: false);

            var trustedIp = await SendAsync(options, "10.0.0.5", "203.0.113.9");
            var untrustedIp = await SendAsync(options, "192.0.2.5", "203.0.113.9");

            Assert.Equal("203.0.113.9", trustedIp);
            Assert.Equal("192.0.2.5", untrustedIp);
        }

        [Fact]
        public async Task MultiHop_TrustedChain_ReachesRealClientAndIgnoresSpoofedLeftmost()
        {
            var options = ForwardedHeaderPolicy.Build(
                new ForwardedHeadersSettings
                {
                    KnownProxies = "127.0.0.1,::1",
                    KnownIPNetworks = "10.0.0.0/8,162.158.0.0/15,104.16.0.0/13",
                    ForwardLimit = 3
                },
                isDevelopment: false);

            var effectiveIp = await SendAsync(
                options,
                "127.0.0.1",
                "203.0.113.9,102.88.109.100,162.159.114.86,10.28.136.233");

            Assert.Equal("102.88.109.100", effectiveIp);
        }

        [Fact]
        public async Task MultiHop_UntrustedIntermediate_StopsAtUntrustedHop()
        {
            var options = ForwardedHeaderPolicy.Build(
                new ForwardedHeadersSettings
                {
                    KnownProxies = "127.0.0.1",
                    KnownIPNetworks = "10.0.0.0/8",
                    ForwardLimit = 3
                },
                isDevelopment: false);

            var effectiveIp = await SendAsync(
                options,
                "127.0.0.1",
                "203.0.113.9,102.88.109.100,162.159.114.86,10.28.136.233");

            Assert.Equal("162.159.114.86", effectiveIp);
        }

        private static async Task<string> SendAsync(
            Microsoft.AspNetCore.Builder.ForwardedHeadersOptions options,
            string peerIp,
            string forwardedFor)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();

            await using var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(peerIp);
                await next();
            });
            app.UseForwardedHeaders(options);
            app.Run(context => context.Response.WriteAsync(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown"));
            await app.StartAsync();

            using var client = app.GetTestClient();
            client.DefaultRequestHeaders.Add("X-Forwarded-For", forwardedFor);
            return await client.GetStringAsync("/");
        }
    }
}
