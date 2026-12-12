using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using WSAS.Service.Options;

namespace WSAS.Service.Auth;

internal sealed class ApiKeyValidator
{
    private readonly string _headerName;
    private readonly int _maxHeaderBytes;
    private readonly byte[] _expectedKeySha256;

    public ApiKeyValidator(IOptions<WsasAuthenticationOptions> options)
    {
        WsasAuthenticationOptions value = options.Value;
        _headerName = value.HeaderName;
        _maxHeaderBytes = value.MaxHeaderBytes;
        _expectedKeySha256 = SHA256.HashData(Encoding.UTF8.GetBytes(value.ApiKey));
    }

    public bool IsValid(HttpRequest request, out string failureReason)
    {
        if (!request.Headers.TryGetValue(_headerName, out StringValues headerValues))
        {
            failureReason = "Missing API key header.";
            return false;
        }

        if (headerValues.Count != 1)
        {
            failureReason = "Multiple API key headers are not permitted.";
            return false;
        }

        string? providedKey = headerValues[0];
        if (string.IsNullOrEmpty(providedKey))
        {
            failureReason = "API key header is empty.";
            return false;
        }

        if (Encoding.UTF8.GetMaxByteCount(providedKey.Length) > _maxHeaderBytes
            && Encoding.UTF8.GetByteCount(providedKey) > _maxHeaderBytes)
        {
            failureReason = "API key header exceeds maximum allowed length.";
            return false;
        }

        Span<byte> utf8Buffer = stackalloc byte[_maxHeaderBytes];
        int written = Encoding.UTF8.GetBytes(providedKey.AsSpan(), utf8Buffer);
        if (written > _maxHeaderBytes)
        {
            failureReason = "API key header exceeds maximum allowed length.";
            return false;
        }

        Span<byte> candidateHash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.TryHashData(utf8Buffer[..written], candidateHash, out _);

        if (!CryptographicOperations.FixedTimeEquals(_expectedKeySha256, candidateHash))
        {
            failureReason = "Invalid API key.";
            return false;
        }

        failureReason = string.Empty;
        return true;
    }
}
