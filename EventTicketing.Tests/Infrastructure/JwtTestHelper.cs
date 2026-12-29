using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace EventTicketing.Tests.Infrastructure
{
    public static class JwtTestHelper
    {
        public static string CreateAccessToken(Guid userId, params string[] roles)
        {
            var claims = new List<Claim>
            {
                new("sub", userId.ToString()),
                new("email", $"user-{userId:N}@example.invalid")
            };
            claims.AddRange(roles.Select(role => new Claim("role", role)));

            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ApiFactory.JwtKey));
            var token = new JwtSecurityToken(
                issuer: "EventTicketing.Tests",
                audience: "EventTicketing.Tests",
                claims: claims,
                notBefore: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.AddMinutes(5),
                signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

            var handler = new JwtSecurityTokenHandler
            {
                OutboundClaimTypeMap = new Dictionary<string, string>()
            };
            return handler.WriteToken(token);
        }

        private static byte[] DecodePayload(string token)
        {
            var parts = token.Split('.');
            if (parts.Length < 2)
            {
                throw new InvalidOperationException("Token is not a JWT.");
            }

            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            return Convert.FromBase64String(payload);
        }

        public static string GetUserId(string token)
        {
            using var document = JsonDocument.Parse(DecodePayload(token));
            return document.RootElement.GetProperty("sub").GetString()
                ?? throw new InvalidOperationException("Token has no subject.");
        }

        public static JsonDocument ReadPayload(string token)
        {
            return JsonDocument.Parse(DecodePayload(token));
        }

        public static string GetClaim(string token, string claim)
        {
            using var document = ReadPayload(token);
            return document.RootElement.GetProperty(claim).GetString() ?? string.Empty;
        }

        public static string DecodeText(string token)
        {
            return Encoding.UTF8.GetString(DecodePayload(token));
        }
    }
}
