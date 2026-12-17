using System.Text.RegularExpressions;

namespace GodForge.UnitTests.Infrastructure.Configuration;

public sealed class NginxSignalRLoggingTests
{
    [Fact]
    public void NginxConf_SanitizesAccessLogsAndDisablesHubQueryTokenLoggingWhilePreservingWebSocketUpgrade()
    {
        var repoRoot = FindRepoRoot();
        var nginxPath = Path.Combine(repoRoot, "GodForge-FE", "nginx.conf");
        Assert.True(File.Exists(nginxPath), $"Expected nginx.conf at {nginxPath}");

        var content = File.ReadAllText(nginxPath);

        // 1. Custom sanitized log_format must exist and NEVER log full $request, $args, $query_string, or $http_referer.
        var logFormatMatch = Regex.Match(content, @"log_format\s+godforge_sanitized\s+(?<body>[^;]+);", RegexOptions.Singleline);
        Assert.True(logFormatMatch.Success, "nginx.conf must define log_format godforge_sanitized.");
        var formatBody = logFormatMatch.Groups["body"].Value;
        Assert.Contains("$request_method", formatBody);
        Assert.Contains("$uri", formatBody);
        Assert.DoesNotContain("$request\"", formatBody);
        Assert.DoesNotContain("$request ", formatBody);
        Assert.DoesNotContain("$args", formatBody);
        Assert.DoesNotContain("$query_string", formatBody);
        Assert.DoesNotContain("$http_referer", formatBody);
        Assert.Contains("access_log /var/log/nginx/access.log godforge_sanitized;", content);

        // 2. /hubs/ location must disable access logs (or avoid query logging) while preserving WebSocket Upgrade/Connection.
        var hubsMatch = Regex.Match(content, @"location\s+/hubs/\s*\{(?<body>[^}]+)\}", RegexOptions.Singleline);
        Assert.True(hubsMatch.Success, "nginx.conf must configure location /hubs/.");
        var hubsBody = hubsMatch.Groups["body"].Value;
        Assert.Contains("access_log off;", hubsBody);
        Assert.Contains("proxy_http_version 1.1;", hubsBody);
        Assert.Contains("proxy_set_header Upgrade $http_upgrade;", hubsBody);
        Assert.Contains("proxy_set_header Connection $connection_upgrade;", hubsBody);
        Assert.Contains("map $http_upgrade $connection_upgrade", content);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "GodForge-FE")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate GodForge repository root.");
    }
}
