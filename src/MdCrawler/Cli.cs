namespace MdCrawler;

internal static class Cli
{
    private const string Help = """
        Usage: md-crawler <file.md|https://host/path/file.md> [-o <file>] [--allow-parent]

        Merge locally linked .md and .markdown files, recursively, once per file.
        Default output is stdout. Errors go to stderr with exit code 1.
        Broken linked documents warn on stderr and are skipped.

          -o, --output <file>  Write to a UTF-8 file instead of stdout.
          --allow-parent       Allow leaving the input directory, but stay on the
                               same drive (files) or origin (URLs).
          -h, --help           Show this help.
        """;

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            string? input = null;
            string? destination = null;
            var allowParent = false;
            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "-h" or "--help":
                        await output.WriteLineAsync(Help);
                        return 0;
                    case "--allow-parent":
                        allowParent = true;
                        break;
                    case "-o" or "--output":
                        if (destination is not null || ++i == args.Length || args[i].StartsWith('-'))
                        {
                            throw new ArgumentException("--output requires one file path.");
                        }

                        destination = args[i];
                        break;
                    default:
                        if (args[i].StartsWith('-') || input is not null)
                        {
                            throw new ArgumentException($"Unexpected argument: {args[i]}");
                        }

                        input = args[i];
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(input))
            {
                throw new ArgumentException("An input Markdown file or URL is required. Use --help for usage.");
            }

            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = new HttpClient(handler);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MdCrawler/1.0");
            var mergedContent = await new Crawler(client, error).MergeAsync(input, allowParent, destination);
            if (destination is null)
            {
                await output.WriteAsync(mergedContent);
            }
            else
            {
                await File.WriteAllTextAsync(destination, mergedContent);
            }

            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException
                                      or IOException
                                      or UnauthorizedAccessException
                                      or HttpRequestException
                                      or OperationCanceledException
                                      or NotSupportedException)
        {
            await error.WriteLineAsync($"md-crawler: {ex.Message}");
            return 1;
        }
    }
}