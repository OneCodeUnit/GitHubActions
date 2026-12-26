using System.Diagnostics;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace Workflows.Tests;

public sealed class LatestTagTests
{
    [Theory]
    [InlineData("missing", "POST", true)]
    [InlineData("older", "PATCH", true)]
    [InlineData("same", "", true)]
    [InlineData("annotated", "PATCH", true)]
    [InlineData("prerelease", "", false)]
    [InlineData("outside", "", false)]
    [InlineData("incomplete", "", false)]
    [InlineData("changed", "", false)]
    public async Task OnlyPromotesTheCurrentCompleteRelease(string scenario, string expected, bool success)
    {
        using var reader = File.OpenText(Path.Combine(AppContext.BaseDirectory, "sync-latest.yml"));
        var workflow = new YamlStream();
        workflow.Load(reader);
        var root = workflow.Documents.Single().RootNode;
        Assert.False(((YamlMappingNode)root["on"]).Children.ContainsKey("push"));
        var script = root["jobs"]["sync"]["steps"][0]["run"].ToString();

        var dir = Directory.CreateTempSubdirectory("tag-test-");
        try
        {
            var start = new ProcessStartInfo("/bin/bash")
            {
                WorkingDirectory = dir.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { "-eo", "pipefail", "-c", FakeGitHub + "\n" + script }
            };
            start.Environment.Clear();
            start.Environment["PATH"] = "/usr/bin:/bin";
            start.Environment["GITHUB_REPOSITORY"] = "Example/Workflows";
            start.Environment["GITHUB_STEP_SUMMARY"] = "summary";
            start.Environment["SCENARIO"] = scenario;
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
            Assert.True((process.ExitCode == 0) == success, $"{await output} {await errors}");
            var log = Path.Combine(dir.FullName, "writes");
            Assert.Equal(expected, File.Exists(log) ? File.ReadAllText(log).Trim() : "");
        }
        finally { dir.Delete(recursive: true); }
    }

    private const string FakeGitHub = """
        target=0123456789012345678901234567890123456789
        gh() {
          [[ $1 == api ]] || return 2
          case "$2" in
            */releases/latest)
              if [[ $SCENARIO == prerelease ]]; then echo v1.2.0-beta
              elif [[ $SCENARIO == changed && -f checked ]]; then echo v2.0.0
              else echo v1.2.0; touch checked; fi ;;
            */git/ref/tags/v1.2.0)
              if [[ $SCENARIO == annotated ]]; then echo '{"type":"tag","sha":"object"}'
              else echo "{\"type\":\"commit\",\"sha\":\"$target\"}"; fi ;;
            */git/tags/object) echo "{\"type\":\"commit\",\"sha\":\"$target\"}" ;;
            */compare/*) if [[ $SCENARIO == outside ]]; then echo other; else echo "$target"; fi ;;
            */contents/*) [[ $SCENARIO != incomplete ]] ;;
            */git/matching-refs/tags/latest)
              case "$SCENARIO" in
                missing) return 0 ;;
                same) echo "$target" ;;
                *) echo old ;;
              esac ;;
            --method)
              echo "$3" >> writes
              [[ "$*" == *"sha=$target"* ]] || return 2
              case "$3" in
                POST) [[ $4 == */git/refs && "$*" == *"ref=refs/tags/latest"* ]] ;;
                PATCH) [[ $4 == */git/refs/tags/latest && "$*" == *"force=true"* ]] ;;
                *) return 2 ;;
              esac ;;
            */git/ref/tags/latest) echo "$target" ;;
            *) return 2 ;;
          esac
        }
        """;
}
