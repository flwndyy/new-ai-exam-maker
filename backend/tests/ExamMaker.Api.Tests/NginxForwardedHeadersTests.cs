using Xunit;

namespace ExamMaker.Api.Tests;

public sealed class NginxForwardedHeadersTests
{
    // Browsers reach Nginx directly (no CloudFront, docs/context.md 5.3), so the client IP must
    // come from the TCP peer. Appending or trusting a client-sent header would let callers spoof it.
    [Fact]
    public void Overwrites_forwarded_for_with_the_tcp_peer_address()
    {
        var config = File.ReadAllText(FindRepositoryFile("infra", "nginx", "exammaker.conf.example"));

        Assert.Contains("proxy_set_header X-Forwarded-For $remote_addr;", config);
        Assert.DoesNotContain("$proxy_add_x_forwarded_for", config);
        Assert.DoesNotContain("$http_cloudfront_viewer_address", config);
        Assert.DoesNotContain("$http_x_forwarded_for", config);
    }

    private static string FindRepositoryFile(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(new[] { directory.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate the repository file.");
    }
}
