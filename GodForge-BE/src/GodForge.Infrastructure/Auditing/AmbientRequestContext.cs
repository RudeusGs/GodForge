using System.Diagnostics;
using GodForge.Application.Common.Interfaces;

namespace GodForge.Infrastructure.Auditing;

/// <summary>
/// Non-HTTP request context used by background processes (the Worker) and by any
/// infrastructure service that is shared between the API and the Worker.
///
/// The API overrides this registration with <c>HttpRequestContext</c> so a real HTTP
/// request supplies the client IP, user agent and correlation id. In a background
/// process there is no HTTP request, so the correlation id falls back to the current
/// trace id and the client metadata stays empty.
///
/// The fallback MUST never throw: an audit write is a security record, and failing to
/// record it because there is no HTTP context would be a silent loss of audit data.
/// </summary>
public sealed class AmbientRequestContext : IRequestContext
{
    public string CorrelationId
    {
        get
        {
            var activity = Activity.Current;
            var traceId = activity?.TraceId.ToString();
            if (!string.IsNullOrWhiteSpace(traceId) && traceId != "00000000000000000000000000000000")
                return traceId;
            return Guid.NewGuid().ToString("N");
        }
    }

    public string? IpAddress => null;

    public string? UserAgent => null;
}
