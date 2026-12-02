using System.Net;
using System.Text;

using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace MdCrawler;

internal sealed class Crawler(HttpClient client, TextWriter? warnings = null)
{
    private const int MaxRedirects = 9;

    private static readonly StringComparer FileComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal async Task<string> MergeAsync(string input, bool allowParent = false, string? outputPath = null)
    {
        var isWebSource = Uri.TryCreate(input, UriKind.Absolute, out var inputUri)
                          && inputUri.Scheme is "http" or "https";
        if (!isWebSource && !Path.IsPathRooted(input) && input.Contains("://", StringComparison.Ordinal))
        {
            throw new ArgumentException("Only local files and HTTP(S) URLs are supported.");
        }

        var startLocation = isWebSource ? WithoutFragment(inputUri!).AbsoluteUri : PhysicalPath(input);
        var crawlRootUri = isWebSource ? new Uri(new Uri(startLocation), ".") : null;
        var rootDirectoryPath = isWebSource ? null : Path.GetDirectoryName(startLocation)!;
        var rootDrive = isWebSource ? null : Path.GetPathRoot(startLocation)!;
        var destinationPath = outputPath is null ? null : PhysicalPath(outputPath);
        var visitedLocations = new HashSet<string>(isWebSource ? StringComparer.Ordinal : FileComparer);
        var pendingLocations = new Stack<string>();
        var mergedContent = new StringBuilder();
        pendingLocations.Push(startLocation);

        if (!IsMarkdown(isWebSource ? new Uri(startLocation).AbsolutePath : startLocation))
        {
            throw new ArgumentException("The input must have a .md or .markdown extension.");
        }

        bool IsInScope(string candidateLocation)
        {
            if (!isWebSource)
            {
                return FileComparer.Equals(Path.GetPathRoot(candidateLocation), rootDrive)
                       && (allowParent || IsUnder(candidateLocation, rootDirectoryPath!));
            }

            var candidateUri = new Uri(candidateLocation);
            return candidateUri.Scheme == crawlRootUri!.Scheme && candidateUri.IdnHost == crawlRootUri.IdnHost
                   && candidateUri.Port == crawlRootUri.Port && string.IsNullOrEmpty(candidateUri.UserInfo)
                   && (allowParent || ScopePath(candidateUri).StartsWith(ScopePath(crawlRootUri), StringComparison.Ordinal));
        }

        while (pendingLocations.TryPop(out var documentLocation))
        {
            if (!visitedLocations.Add(documentLocation))
            {
                continue;
            }

            if (!isWebSource && destinationPath is not null && FileComparer.Equals(documentLocation, destinationPath))
            {
                throw new IOException("The output file must not overwrite an input document.");
            }

            var isInputDocument = documentLocation == startLocation;
            string documentContent;
            try
            {
                if (isWebSource)
                {
                    var documentUri = new Uri(documentLocation);
                    var requestedLocation = documentLocation;
                    var redirectedLocations = new HashSet<string>(StringComparer.Ordinal) { documentLocation };
                    for (var redirectCount = 0; ; redirectCount++)
                    {
                        using var httpResponse = await client.GetAsync(documentUri);
                        if (httpResponse.StatusCode is HttpStatusCode.MovedPermanently
                                                    or HttpStatusCode.Redirect
                                                    or HttpStatusCode.SeeOther
                                                    or HttpStatusCode.TemporaryRedirect
                                                    or HttpStatusCode.PermanentRedirect)
                        {
                            var redirectTarget = httpResponse.Headers.Location
                                ?? throw new HttpRequestException($"Redirect without Location: {documentUri}");
                            documentUri = WithoutFragment(new Uri(documentUri, redirectTarget));
                            if (!IsInScope(documentUri.AbsoluteUri))
                            {
                                throw new HttpRequestException($"Redirect leaves the crawl boundary: {documentUri}");
                            }

                            if (redirectCount >= MaxRedirects || !redirectedLocations.Add(documentUri.AbsoluteUri))
                            {
                                throw new HttpRequestException($"Too many redirects or a redirect loop: {documentUri}");
                            }

                            continue;
                        }

                        httpResponse.EnsureSuccessStatusCode();
                        documentLocation = documentUri.AbsoluteUri;

                        // Redirect aliases share the final document and its relative-link base.
                        if (documentLocation != requestedLocation && !visitedLocations.Add(documentLocation))
                        {
                            documentContent = "";
                            break;
                        }

                        documentContent = await httpResponse.Content.ReadAsStringAsync();
                        break;
                    }

                    if (documentContent.Length == 0)
                    {
                        continue;
                    }
                }
                else
                {
                    documentContent = await File.ReadAllTextAsync(documentLocation);
                }
            }
            catch (Exception ex) when (!isInputDocument && ex is IOException
                                                              or UnauthorizedAccessException
                                                              or HttpRequestException
                                                              or OperationCanceledException)
            {
                await WarnAsync(documentLocation, ex);
                continue;
            }

            if (mergedContent.Length > 0)
            {
                mergedContent.Append("\n\n---\n\n");
            }

            mergedContent.Append(documentContent);

            var markdownLinks = Markdown.Parse(documentContent).Descendants<LinkInline>()
                .Where(markdownLink => !markdownLink.IsImage && !string.IsNullOrWhiteSpace(markdownLink.Url))
                .Select(markdownLink => markdownLink.Url!);
            var linkTargets = new List<string>();
            foreach (var markdownLink in markdownLinks)
            {
                if (markdownLink.StartsWith('#'))
                {
                    continue;
                }

                string linkTarget;
                if (isWebSource)
                {
                    // Absolute and protocol-relative URLs are never local document links.
                    if (markdownLink.StartsWith("//", StringComparison.Ordinal) || markdownLink.Contains('\\')
                        || Uri.TryCreate(markdownLink, UriKind.Absolute, out var absoluteLinkUri) && !absoluteLinkUri.IsFile)
                    {
                        continue;
                    }

                    if (!Uri.TryCreate(new Uri(documentLocation), markdownLink, out var resolvedUri)
                        || !IsMarkdown(Uri.UnescapeDataString(resolvedUri.AbsolutePath)))
                    {
                        continue;
                    }

                    linkTarget = WithoutFragment(resolvedUri).AbsoluteUri;
                }
                else
                {
                    if (Uri.TryCreate(markdownLink, UriKind.Absolute, out var absoluteLinkUri) && !absoluteLinkUri.IsFile)
                    {
                        continue;
                    }

                    var linkedPath = markdownLink.Split('?', '#')[0];
                    if (linkedPath.Length == 0)
                    {
                        continue;
                    }

                    linkedPath = absoluteLinkUri?.IsFile == true ? absoluteLinkUri.LocalPath : Uri.UnescapeDataString(linkedPath);
                    if (!IsMarkdown(linkedPath))
                    {
                        continue;
                    }

                    try
                    {
                        linkTarget = PhysicalPath(Path.Combine(Path.GetDirectoryName(documentLocation)!, linkedPath));
                    }
                    catch (Exception ex) when (ex is IOException
                                                  or UnauthorizedAccessException
                                                  or ArgumentException
                                                  or NotSupportedException)
                    {
                        await WarnAsync(markdownLink, ex);
                        continue;
                    }
                }

                if (IsInScope(linkTarget))
                {
                    linkTargets.Add(linkTarget);
                }
            }

            for (var targetIndex = linkTargets.Count - 1; targetIndex >= 0; targetIndex--)
            {
                pendingLocations.Push(linkTargets[targetIndex]);
            }
        }

        return mergedContent.ToString();
    }

    private Task WarnAsync(string linkTarget, Exception exception)
        => (warnings ?? Console.Error).WriteLineAsync($"md-crawler: warning: Cannot follow Markdown link '{linkTarget}': {exception.Message}");

    private static bool IsMarkdown(string markdownPath)
        => Path.GetExtension(markdownPath).Equals(".md", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(markdownPath).Equals(".markdown", StringComparison.OrdinalIgnoreCase);

    private static Uri WithoutFragment(Uri sourceUri)
        => new UriBuilder(sourceUri) { Fragment = "" }.Uri;

    private static string ScopePath(Uri sourceUri)
    {
        // Check decoded separators/dot segments too, not just the URI's escaped spelling.
        var decodedPath = Uri.UnescapeDataString(sourceUri.AbsolutePath).Replace('\\', '/');
        var pathSegments = new List<string>();
        foreach (var pathSegment in decodedPath.Split('/'))
        {
            if (pathSegment is "" or ".")
            {
                continue;
            }

            if (pathSegment == "..")
            {
                if (pathSegments.Count > 0)
                {
                    pathSegments.RemoveAt(pathSegments.Count - 1);
                }
            }
            else
            {
                pathSegments.Add(pathSegment);
            }
        }

        var normalizedPath = "/" + string.Join('/', pathSegments);
        return pathSegments.Count > 0 && decodedPath.EndsWith('/') ? normalizedPath + "/" : normalizedPath;
    }

    private static bool IsUnder(string candidatePath, string rootDirectoryPath)
        => candidatePath.StartsWith(Path.EndsInDirectorySeparator(rootDirectoryPath) ? rootDirectoryPath : rootDirectoryPath + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string PhysicalPath(string inputPath)
    {
        var fullPath = Path.GetFullPath(inputPath);
        var rootPath = Path.GetPathRoot(fullPath)!;
        var currentPath = rootPath;
        foreach (var pathSegment in fullPath[rootPath.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (pathSegment.Length == 0)
            {
                continue;
            }

            currentPath = Path.Combine(currentPath, pathSegment);
            FileSystemInfo fileSystemEntry = Directory.Exists(currentPath) ? new DirectoryInfo(currentPath) : new FileInfo(currentPath);
            if (fileSystemEntry.LinkTarget is not null)
            {
                currentPath = fileSystemEntry.ResolveLinkTarget(true)?.FullName
                              ?? throw new IOException($"Cannot resolve symbolic link: {currentPath}");
            }
        }

        return currentPath;
    }
}