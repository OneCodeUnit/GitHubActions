using System.Diagnostics;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace Workflows.Tests;

public sealed class ReleaseTests : IDisposable
{
    private const string Image = "ghcr.io/example/app";
    private const string Validate = "Validate SemVer and registry path";
    private const string Revision = "Verify revision";
    private const string Publish = "Publish version and revision without replacing different content";
    private const string Promote = "Promote highest stable version";

    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("workflow-test-");
    private readonly YamlNode job;
    private readonly Dictionary<string, YamlNode> steps;

    public ReleaseTests()
    {
        using var reader = File.OpenText(Path.Combine(AppContext.BaseDirectory, "docker-publish.yml"));
        var workflow = new YamlStream();
        workflow.Load(reader);
        job = workflow.Documents.Single().RootNode["jobs"]["publish"];
        steps = ((YamlSequenceNode)job["steps"]).Children
            .Where(step => ((YamlMappingNode)step).Children.ContainsKey("run"))
            .ToDictionary(step => step["name"].ToString());
    }

    public void Dispose() => directory.Delete(recursive: true);

    [Fact]
    public void OnlyVersionPushesPublishAndOnlyStableVersionsPromote()
    {
        Assert.Equal("github.event_name == 'push' && startsWith(github.ref, 'refs/tags/v')", job["if"].ToString());
        Assert.Equal("${{ !contains(env.VERSION, '-') }}", steps[Promote]["if"].ToString());
        Assert.Equal(4, steps.Count);
    }

    [Theory]
    [InlineData("v1.0.0")]
    [InlineData("v0.1.12")]
    [InlineData("v10.3.0-rc.1")]
    [InlineData("v2.3.0-alpha-2")]
    public async Task ResolvesVersionAndLowercaseImage(string tag)
    {
        await RunAsync(Validate, tag: tag);
        Assert.Equal(new[] { $"VERSION={tag[1..]}", $"IMAGE={Image}" },
            File.ReadAllLines(Path.Combine(directory.FullName, "vars")));
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("v1.0")]
    [InlineData("v01.0.0")]
    [InlineData("v1.1.1-01")]
    [InlineData("v1.2.3+build")]
    [InlineData("v1.2.3-")]
    [InlineData("v1.2.3-rc..1")]
    public async Task RejectsInvalidTags(string tag) =>
        await RunAsync(Validate, tag: tag, success: false);

    [Fact]
    public async Task RequiresMatchingRevision()
    {
        await RunAsync(Revision);
        await RunAsync(Revision, sha: "wrong", success: false);
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("different")]
    public async Task RefusesRegistryErrorsAndConflicts(string mode) =>
        Assert.DoesNotContain("push ", await RunAsync(Publish, mode: mode, success: false));

    [Fact]
    public async Task IdenticalImageIsNotRepublished() =>
        Assert.Empty(await RunAsync(Publish, mode: "abc"));

    [Fact]
    public async Task NewImageGetsVersionAndSha() =>
        Assert.Equal($"push {Image}:1.10.0\npush {Image}:sha-1234", await RunAsync(Publish));

    [Fact]
    public async Task HighestStableVersionWins()
    {
        Assert.Equal($"push {Image}:latest", await RunAsync(Promote));
        Assert.Empty(await RunAsync(Promote, version: "1.9.0"));
    }

    private async Task<string> RunAsync(string step, bool success = true, string tag = "v1.10.0",
        string sha = "1234", string version = "1.10.0", string mode = "missing")
    {
        var start = new ProcessStartInfo("/bin/bash")
        {
            WorkingDirectory = directory.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            ArgumentList = { "-eo", "pipefail", "-c", FakeRegistry + "\n" + steps[step]["run"].ToString() }
        };
        var env = start.Environment;
        env.Clear();
        env["PATH"] = "/usr/bin:/bin";
        env["HOME"] = env["RUNNER_TEMP"] = directory.FullName;
        env["GITHUB_ENV"] = Path.Combine(directory.FullName, "vars");
        env["GITHUB_REPOSITORY"] = "Example/App";
        env["GITHUB_REF_NAME"] = tag;
        env["GITHUB_SHA"] = sha;
        env["IMAGE"] = Image;
        env["VERSION"] = version;
        env["MODE"] = mode;

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        var result = (await output).Trim();
        Assert.True((process.ExitCode == 0) == success, $"{step} exited {process.ExitCode}: {result} {await errors}");
        return result;
    }

    private const string FakeRegistry = """
        docker() {
          case "$1" in
            image) echo sha256:abc ;;
            inspect) echo 1234 ;;
            push) echo "push $2" ;;
            load|tag) return 0 ;;
            *) return 2 ;;
          esac
        }
        skopeo() {
          if [[ "$1" == list-tags ]]; then
            echo '{"Tags":["1.9.0","1.10.0","2.0.0-rc.1","latest","sha-1234"]}'
          elif [[ "$MODE" == missing ]]; then
            echo "manifest unknown" >&2; return 1
          elif [[ "$MODE" == denied ]]; then
            echo "unauthorized" >&2; return 1
          else
            printf '{"config":{"digest":"sha256:%s"}}' "$MODE"
          fi
        }
        """;
}
