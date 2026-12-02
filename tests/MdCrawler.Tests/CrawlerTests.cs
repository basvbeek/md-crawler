using System.Diagnostics;
using System.Net;

namespace MdCrawler.Tests;

public sealed class CrawlerTests : IDisposable
{
    private readonly string _testDirectoryPath = Path.Combine(Path.GetTempPath(), "md-crawler-tests-" + Guid.NewGuid());

    public CrawlerTests() => Directory.CreateDirectory(_testDirectoryPath);

    [Fact]
    public async Task LocalGraphUsesDepthFirstOrderAndParsesMarkdownLinksOnly()
    {
        var indexFilePath = Write("docs/index.md", """
            # Index
            [first][chapter]
            [duplicate](chapter/one.md#heading)
            [last](last.MARKDOWN?view=1)
            ![image](missing.md)
            ` [inline code](missing.md) `
            ```
            [code](missing.md)
            ```
            [chapter]: chapter/one.md "Chapter"
            """);
        var firstChapterPath = Write("docs/chapter/one.md", "# One\n[up within root](../two%20words.md)\n[cycle](../index.md)");
        var secondDocumentPath = Write("docs/two words.md", "# Two");
        var lastDocumentPath = Write("docs/last.MARKDOWN", "# Last");
        using var httpClient = new HttpClient(new StubHandler());

        var mergedContent = await new Crawler(httpClient).MergeAsync(indexFilePath);

        Assert.Equal(string.Join("\n\n---\n\n",
            await File.ReadAllTextAsync(indexFilePath), await File.ReadAllTextAsync(firstChapterPath),
            await File.ReadAllTextAsync(secondDocumentPath), await File.ReadAllTextAsync(lastDocumentPath)), mergedContent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalBoundaryIsInputDirectoryUnlessParentsAreAllowed(bool allowParent)
    {
        var outsideDocumentPath = Write("outside.md", "# Outside");
        Write("docs-other/sibling.md", "# Sibling");
        var indexFilePath = Write("docs/index.md", $"""
            # Index
            [parent](../outside.md)
            [prefix sibling](../docs-other/sibling.md)
            [absolute](<{outsideDocumentPath}>)
            [remote](https://other.invalid/missing.md)
            [asset](missing.pdf)
            """);
        using var httpClient = new HttpClient(new StubHandler());

        var mergedContent = await new Crawler(httpClient).MergeAsync(indexFilePath, allowParent);

        Assert.Equal(allowParent, mergedContent.Contains("# Outside"));
        Assert.Equal(allowParent, mergedContent.Contains("# Sibling"));
        Assert.Equal(allowParent ? 1 : 0, mergedContent.Split("# Outside").Length - 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectoryLinksCannotBypassScopeAndAliasesAreIncludedOnce(bool allowParent)
    {
        var indexFilePath = Write("docs/index.md", "[escape](escape/outside.md)\n[alias](alias/one.md)\n[real](real/one.md)");
        Write("outside/outside.md", "# Outside");
        Write("docs/real/one.md", "# One");
        CreateDirectoryLink(Path.Combine(_testDirectoryPath, "docs", "escape"), Path.Combine(_testDirectoryPath, "outside"));
        CreateDirectoryLink(Path.Combine(_testDirectoryPath, "docs", "alias"), Path.Combine(_testDirectoryPath, "docs", "real"));
        using var httpClient = new HttpClient(new StubHandler());

        var mergedContent = await new Crawler(httpClient).MergeAsync(indexFilePath, allowParent);

        Assert.Equal(allowParent, mergedContent.Contains("# Outside"));
        Assert.Equal(1, mergedContent.Split("# One").Length - 1);
    }

    [Fact]
    public async Task AllowParentStillRejectsOtherDriveOrShare()
    {
        var otherDriveRoot = OperatingSystem.IsWindows()
            ? (Path.GetPathRoot(_testDirectoryPath)!.StartsWith("Z:", StringComparison.OrdinalIgnoreCase) ? @"Y:\" : @"Z:\")
            : "//other-share/";
        if (!OperatingSystem.IsWindows())
        {
            return; // Unix has no drive-letter or UNC-share boundary.
        }

        var indexFilePath = Write("docs/index.md", $"[other drive](<{otherDriveRoot}must-not-read.md>)");
        using var httpClient = new HttpClient(new StubHandler());

        Assert.Equal(await File.ReadAllTextAsync(indexFilePath), await new Crawler(httpClient).MergeAsync(indexFilePath, true));
    }

    [Fact]
    public async Task UrlGraphIgnoresAbsoluteLinksAndUsesEachDocumentsDirectory()
    {
        var httpHandler = new StubHandler();
        httpHandler.Add("/docs/index.md", """
            # Index
            [child](chapter/one.md#section)
            [duplicate](chapter/one.md)
            [absolute](https://example.test/docs/missing.md)
            [network](//example.test/docs/missing.md)
            [other](https://other.test/docs/missing.md)
            ![image](missing.md)
            """);
        httpHandler.Add("/docs/chapter/one.md", "# One\n[two](../two%20words.markdown?q=1)\n[cycle](../index.md)");
        httpHandler.Add("/docs/two%20words.markdown?q=1", "# Two");
        using var httpClient = new HttpClient(httpHandler);

        var mergedContent = await new Crawler(httpClient).MergeAsync("https://example.test/docs/index.md#top");

        Assert.EndsWith("# Two", mergedContent);
        Assert.Equal([
            "https://example.test/docs/index.md",
            "https://example.test/docs/chapter/one.md",
            "https://example.test/docs/two%20words.markdown?q=1"
        ], httpHandler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UrlBoundaryAllowsRootAndParentOnlyWithFlag(bool allowParent)
    {
        var httpHandler = new StubHandler();
        httpHandler.Add("/docs/index.md", """
            # Index
            [up](../parent.md)
            [root](/root.md)
            [prefix sibling](../docs-other/sibling.md)
            [encoded escape](%2e%2e%2fescape.md)
            [different domain](//other.test/root.md)
            [different port](https://example.test:444/root.md)
            """);
        httpHandler.Add("/parent.md", "# Parent");
        httpHandler.Add("/root.md", "# Root");
        httpHandler.Add("/docs-other/sibling.md", "# Sibling");
        httpHandler.Add("/docs/..%2fescape.md", "# Encoded");
        httpHandler.Add("/docs/%2e%2e%2fescape.md", "# Encoded");
        using var httpClient = new HttpClient(httpHandler);

        var mergedContent = await new Crawler(httpClient).MergeAsync("https://example.test/docs/index.md", allowParent);

        Assert.Equal(allowParent, mergedContent.Contains("# Parent"));
        Assert.Equal(allowParent, mergedContent.Contains("# Root"));
        Assert.Equal(allowParent, mergedContent.Contains("# Sibling"));
        Assert.Equal(allowParent, mergedContent.Contains("# Encoded"));
        Assert.All(httpHandler.Requests, requestedUrl => Assert.StartsWith("https://example.test/", requestedUrl));
    }

    [Fact]
    public async Task EncodedLeadingSeparatorsRemainPathsNotAuthoritiesDuringScopeChecks()
    {
        var httpHandler = new StubHandler();
        const string markdownContent = "[encoded authority](/%2fother.test/docs/missing.md)\n[invalid authority](/%2f%5b/docs/missing.md)";
        httpHandler.Add("/docs/index.md", markdownContent);
        using var httpClient = new HttpClient(httpHandler);

        Assert.Equal(markdownContent, await new Crawler(httpClient).MergeAsync("https://example.test/docs/index.md"));
        Assert.Single(httpHandler.Requests);
    }

    [Fact]
    public async Task RedirectsUseFinalBaseAndDeduplicateFinalDocument()
    {
        var httpHandler = new StubHandler();
        httpHandler.Add("/docs/index.md", "[alias](alias.md)\n[final](chapter/one.md)");
        httpHandler.Redirect("/docs/alias.md", "chapter/one.md");
        httpHandler.Add("/docs/chapter/one.md", "# One\n[next](two.md)");
        httpHandler.Add("/docs/chapter/two.md", "# Two");
        using var httpClient = new HttpClient(httpHandler);

        var mergedContent = await new Crawler(httpClient).MergeAsync("https://example.test/docs/index.md");

        Assert.Equal(1, mergedContent.Split("# One").Length - 1);
        Assert.EndsWith("# Two", mergedContent);
    }

    [Theory]
    [InlineData("../outside.md", false)]
    [InlineData("https://other.test/docs/file.md", true)]
    [InlineData("http://example.test/docs/file.md", true)]
    [InlineData("https://example.test:444/docs/file.md", true)]
    [InlineData("index.md", true)]
    public async Task RedirectsCannotEscapeBoundaryOrLoop(string redirectTarget, bool allowParent)
    {
        var httpHandler = new StubHandler();
        httpHandler.Redirect("/docs/index.md", redirectTarget);
        using var httpClient = new HttpClient(httpHandler);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new Crawler(httpClient).MergeAsync("https://example.test/docs/index.md", allowParent));

        Assert.Single(httpHandler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingLocalDocumentsWarnAndContinueToHealthyLinks(bool writeToFile)
    {
        var inputFilePath = Write("index.md", "# Index\n[missing](missing.md)\n[child](child.md)\n[missing folder](absent/file.md)");
        Write("child.md", "# Child\n[nested missing](nested.md)\n[next](next.md)");
        Write("next.md", "# Next");
        var outputFilePath = Write("combined.md", "Existing output");
        using var standardOutput = new StringWriter();
        using var standardError = new StringWriter();

        var exitCode = await Cli.RunAsync(writeToFile ? [inputFilePath, "-o", outputFilePath] : [inputFilePath], standardOutput, standardError);

        Assert.Equal(0, exitCode);
        var mergedContent = writeToFile ? await File.ReadAllTextAsync(outputFilePath) : standardOutput.ToString();
        Assert.Equal(await File.ReadAllTextAsync(inputFilePath) + "\n\n---\n\n"
            + await File.ReadAllTextAsync(Path.Combine(_testDirectoryPath, "child.md")) + "\n\n---\n\n# Next", mergedContent);
        if (writeToFile)
        {
            Assert.Empty(standardOutput.ToString());
        }

        var warningMessages = standardError.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, warningMessages.Length);
        Assert.All(warningMessages, warningMessage => Assert.StartsWith("md-crawler: warning:", warningMessage));
        Assert.Contains("missing.md", standardError.ToString());
        Assert.Contains("nested.md", standardError.ToString());
        Assert.Contains("file.md", standardError.ToString());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("server-error")]
    [InlineData("network")]
    [InlineData("timeout")]
    [InlineData("redirect")]
    public async Task FailedRemoteLinksWarnAndContinue(string failureType)
    {
        var httpHandler = new StubHandler();
        const string inputContent = "[broken](broken.md)\n[healthy](healthy.md)";
        httpHandler.Add("/docs/index.md", inputContent);
        httpHandler.Add("/docs/healthy.md", "# Healthy");
        switch (failureType)
        {
            case "server-error":
                httpHandler.Fail("/docs/broken.md", () => new HttpResponseMessage(HttpStatusCode.InternalServerError));
                break;
            case "network":
                httpHandler.Fail("/docs/broken.md", () => throw new HttpRequestException("Network unavailable"));
                break;
            case "timeout":
                httpHandler.Fail("/docs/broken.md", () => throw new TaskCanceledException("Request timed out"));
                break;
            case "redirect":
                httpHandler.Redirect("/docs/broken.md", "https://other.test/outside.md");
                break;
        }

        using var httpClient = new HttpClient(httpHandler);
        using var warningWriter = new StringWriter();

        var mergedContent = await new Crawler(httpClient, warningWriter).MergeAsync("https://example.test/docs/index.md");

        Assert.Equal(inputContent + "\n\n---\n\n# Healthy", mergedContent);
        Assert.StartsWith("md-crawler: warning:", warningWriter.ToString());
        Assert.Contains("https://example.test/docs/broken.md", warningWriter.ToString());
        Assert.Equal(3, httpHandler.Requests.Count);
        Assert.DoesNotContain(httpHandler.Requests, requestedUrl => requestedUrl.Contains("other.test"));
    }

    [Fact]
    public async Task MissingInputRemainsFatalAndPreservesOutputFile()
    {
        var outputFilePath = Write("combined.md", "Existing output");
        using var standardOutput = new StringWriter();
        using var standardError = new StringWriter();

        Assert.Equal(1, await Cli.RunAsync([Path.Combine(_testDirectoryPath, "missing.md"), "-o", outputFilePath], standardOutput, standardError));
        Assert.Equal("Existing output", await File.ReadAllTextAsync(outputFilePath));
        Assert.Empty(standardOutput.ToString());
        Assert.StartsWith("md-crawler:", standardError.ToString());
        Assert.DoesNotContain("warning:", standardError.ToString());
    }

    [Fact]
    public async Task MissingRemoteInputRemainsFatal()
    {
        using var httpClient = new HttpClient(new StubHandler());
        using var warningWriter = new StringWriter();

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new Crawler(httpClient, warningWriter).MergeAsync("https://example.test/docs/missing.md"));
        Assert.Empty(warningWriter.ToString());
    }

    [Fact]
    public async Task CliSupportsStdoutAndUtf8FileWithoutDiagnosticsOnSuccess()
    {
        var inputFilePath = Write("index.md", "# Hello\n[child](child.md)");
        Write("child.md", "# Child");
        var expectedMergedContent = "# Hello\n[child](child.md)\n\n---\n\n# Child";
        using var standardOutput = new StringWriter();
        using var standardError = new StringWriter();

        Assert.Equal(0, await Cli.RunAsync([inputFilePath], standardOutput, standardError));
        Assert.Equal(expectedMergedContent, standardOutput.ToString());
        standardOutput.GetStringBuilder().Clear();
        var outputFilePath = Path.Combine(_testDirectoryPath, "combined.md");
        Assert.Equal(0, await Cli.RunAsync([inputFilePath, "--output", outputFilePath], standardOutput, standardError));
        Assert.Equal(expectedMergedContent, await File.ReadAllTextAsync(outputFilePath));
        Assert.Empty(standardOutput.ToString());
        Assert.Empty(standardError.ToString());
    }

    [Fact]
    public async Task OutputCannotOverwriteAnySourceDocument()
    {
        var inputFilePath = Write("index.md", "[child](child.md)");
        var childDocumentPath = Write("child.md", "# Child");
        using var standardOutput = new StringWriter();
        using var standardError = new StringWriter();

        Assert.Equal(1, await Cli.RunAsync([inputFilePath, "-o", inputFilePath], standardOutput, standardError));
        Assert.Equal(1, await Cli.RunAsync([inputFilePath, "-o", childDocumentPath], standardOutput, standardError));
        Assert.Equal("# Child", await File.ReadAllTextAsync(childDocumentPath));
        Assert.Empty(standardOutput.ToString());
    }

    [Theory]
    [InlineData()]
    [InlineData("input.md", "--unknown")]
    [InlineData("input.md", "-o")]
    [InlineData("input.md", "extra.md")]
    public async Task InvalidArgumentsFailWithDiagnostics(params string[] arguments)
    {
        using var standardOutput = new StringWriter();
        using var standardError = new StringWriter();

        Assert.Equal(1, await Cli.RunAsync(arguments, standardOutput, standardError));
        Assert.Empty(standardOutput.ToString());
        Assert.Contains("md-crawler:", standardError.ToString());
    }

    private string Write(string relativePath, string fileContent)
    {
        var filePath = Path.Combine(_testDirectoryPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        File.WriteAllText(filePath, fileContent);
        return filePath;
    }

    private static void CreateDirectoryLink(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return;
        }

        // Junctions exercise reparse-point handling without Windows symlink privileges.
        var processStartInfo = new ProcessStartInfo("cmd.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "/c", "mklink", "/J", linkPath, targetPath }
        };
        using var junctionProcess = Process.Start(processStartInfo)!;
        junctionProcess.WaitForExit();
        Assert.True(junctionProcess.ExitCode == 0, junctionProcess.StandardError.ReadToEnd());
    }

    public void Dispose() => Directory.Delete(_testDirectoryPath, recursive: true);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _responsesByPath = [];

        internal List<string> Requests { get; } = [];

        internal void Add(string responsePath, string responseContent)
            => _responsesByPath[responsePath] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(responseContent) };

        internal void Fail(string responsePath, Func<HttpResponseMessage> responseFactory)
            => _responsesByPath[responsePath] = responseFactory;

        internal void Redirect(string responsePath, string redirectLocation)
        {
            _responsesByPath[responsePath] = () =>
                {
                    var redirectResponse = new HttpResponseMessage(HttpStatusCode.Redirect);
                    redirectResponse.Headers.Location = new Uri(redirectLocation, UriKind.RelativeOrAbsolute);
                    return redirectResponse;
                };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage httpRequest, CancellationToken cancellationToken)
        {
            var requestUri = httpRequest.RequestUri!;
            Requests.Add(requestUri.AbsoluteUri);
            return Task.FromResult(_responsesByPath.TryGetValue(requestUri.PathAndQuery, out var responseFactory)
                ? responseFactory()
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}