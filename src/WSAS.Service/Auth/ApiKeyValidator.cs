using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using WSAS.Service.Options;

namespace WSAS.Service.Auth;

/// <summary>
/// Validates incoming request API keys using single-pass UTF-8 stack encoding and
/// constant-time SHA-256 digest comparison.
/// </summary>
internal sealed class ApiKeyValidator
{
    private const string MissingHeaderReason = "Missing API key header.";
    private const string MultipleHeadersReason = "Multiple API key headers are not permitted.";
    private const string EmptyHeaderReason = "API key header is empty.";
    private const string OversizedHeaderReason = "API key header exceeds maximum allowed length.";
    private const string InvalidKeyReason = "Invalid API key.";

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

    /// <summary>
    /// Validates the API key header on <paramref name="request"/> without heap allocation on the hot path.
    /// </summary>
    public bool IsValid(HttpRequest request, out string failureReason)
    {
        if (!request.Headers.TryGetValue(_headerName, out StringValues headerValues))
        {
            failureReason = MissingHeaderReason;
            return false;
        }

        if (headerValues.Count != 1)
        {
            failureReason = MultipleHeadersReason;
            return false;
        }

        string? providedKey = headerValues[0];
        if (string.IsNullOrEmpty(providedKey))
        {
            failureReason = EmptyHeaderReason;
            return false;
        }

        // Encode directly into the bounded stack buffer (validated <= 4096 bytes) in a single pass;
        // TryGetBytes returns false when the UTF-8 byte count exceeds _maxHeaderBytes.
        Span<byte> utf8Buffer = stackalloc byte[_maxHeaderBytes];
        if (!Encoding.UTF8.TryGetBytes(providedKey.AsSpan(), utf8Buffer, out int written))
        {
            failureReason = OversizedHeaderReason;
            return false;
        }

        // Hash and compare fixed-length SHA-256 digests so key-length mismatches cannot leak timing information.
        Span<byte> candidateHash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.TryHashData(utf8Buffer.Slice(0, written), candidateHash, out _);

        if (!CryptographicOperations.FixedTimeEquals(_expectedKeySha256, candidateHash))
        {
            failureReason = InvalidKeyReason;
            return false;
        }

        failureReason = string.Empty;
        return true;
    }
}
