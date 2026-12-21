using System;
using System.Buffers;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Authentication;

namespace Soenneker.Jira.OpenApiClientUtil;

internal sealed class JiraAuthenticationProvider(IConfiguration configuration, Uri baseAddress) : IAuthenticationProvider
{
    private readonly string _pathPrefix = string.Concat(baseAddress.AbsolutePath.AsSpan().TrimEnd('/'), "/");

    public Task AuthenticateRequestAsync(RequestInformation request, Dictionary<string, object>? additionalAuthenticationContext = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Uri uri = request.URI;
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.Authority.Equals(baseAddress.Authority, StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.StartsWith(_pathPrefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Jira credentials may only be sent to the configured HTTPS API base URL.");


        string mode = configuration["Jira:AuthMode"] ?? "Basic";
        string authorization;
        if (mode.Equals("Basic", StringComparison.OrdinalIgnoreCase))
        {
            string email = Required("Jira:Email");
            if (email.Contains(':'))
                throw new InvalidOperationException("Jira:Email cannot contain a colon.");
            authorization = BasicAuthorization(email, Required("Jira:ApiToken"));
        }
        else if (mode.Equals("Bearer", StringComparison.OrdinalIgnoreCase))
            authorization = "Bearer " + Required("Jira:AccessToken");
        else
            throw new InvalidOperationException("Jira:AuthMode must be Basic or Bearer.");

        request.Headers.Remove("Authorization");
        request.Headers.Add("Authorization", authorization);

        return Task.CompletedTask;
    }

    private static string BasicAuthorization(string email, string token)
    {
        int length = checked(Encoding.UTF8.GetByteCount(email) + 1 + Encoding.UTF8.GetByteCount(token));
        byte[]? rented = null;
        Span<byte> bytes = length <= 512 ? stackalloc byte[length] : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            int offset = Encoding.UTF8.GetBytes(email, bytes);
            bytes[offset++] = (byte)':';
            Encoding.UTF8.GetBytes(token, bytes[offset..]);

            const string prefix = "Basic ";
            return string.Create(prefix.Length + System.Buffers.Text.Base64.GetMaxEncodedToUtf8Length(length), bytes, static (destination, source) =>
            {
                prefix.CopyTo(destination);
                if (!Convert.TryToBase64Chars(source, destination[prefix.Length..], out _))
                    throw new InvalidOperationException("Unable to encode the Jira authorization header.");
            });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private string Required(string key)
    {
        string? value = configuration[key];
        return !string.IsNullOrWhiteSpace(value) ? value
            : throw new InvalidOperationException(key + " is required.");
    }
}
