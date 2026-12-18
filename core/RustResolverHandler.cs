using System.Net;

namespace IDMLite.Core;

// Adapter for HttpClient-based metadata resolvers. The Rust client never follows
// redirects itself and never holds a shared cookie jar.
internal sealed class RustResolverHandler(bool follow = true, CookieContainer? cookies = null) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var original = request.RequestUri!;
        var uri = original;
        for (int hop = 0; ; hop++)
        {
            using var next = new HttpRequestMessage(request.Method, uri);
            foreach (var h in request.Headers.NonValidated)
            {
                if (h.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                    h.Key.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
                if (uri.GetLeftPart(UriPartial.Authority) != original.GetLeftPart(UriPartial.Authority) &&
                    !new[] { "User-Agent", "Accept", "Accept-Language", "Range" }.Contains(h.Key, StringComparer.OrdinalIgnoreCase)) continue;
                next.Headers.TryAddWithoutValidation(h.Key, h.Value.ToString());
            }
            next.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            if (cookies?.GetCookieHeader(uri) is { Length: > 0 } jar)
                next.Headers.TryAddWithoutValidation("Cookie", jar);
            var response = await RustEngine.SendAsync(next, ct).ConfigureAwait(false);
            if (cookies != null && response.Headers.TryGetValues("Set-Cookie", out var values))
                foreach (var value in values)
                    try { cookies.SetCookies(uri, value); } catch (CookieException) { }
            if (!follow || (int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                response.Headers.Location is not { } location)
            {
                request.RequestUri = uri;
                response.RequestMessage = request;
                return response;
            }
            response.Dispose();
            if (hop >= 12 || !Uri.TryCreate(uri, location, out var target) ||
                target.Scheme is not ("http" or "https") || uri.Scheme == "https" && target.Scheme != "https")
                throw new HttpRequestException("Invalid resolver redirect.");
            uri = target;
        }
    }
}
