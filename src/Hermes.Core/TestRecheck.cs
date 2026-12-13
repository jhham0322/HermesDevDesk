using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Hermes.Core;

// Volatile provenance, never loaded from a saved session, a model argument or a transcript.
// An observed test assertion failure followed by a measured successful source fix can
// receive one recheck. Arbitrary shell commands, failed writes, permission errors,
// uncertain receipts, changed folders and explicit operation IDs get no new authority.
internal sealed record TestRecheck(string Identity, string FileName, string? NewDigest = null)
{
    private static readonly Regex PythonTest = new(
        @"\Apython(?:\.exe)?(?: -B)? -m unittest(?: -[qv])? test_(?<name>[A-Za-z_][A-Za-z0-9_]{0,78})\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    private static readonly Regex LiteralWrite = new(
        @"\ASet-Content -LiteralPath '(?<name>[A-Za-z_][A-Za-z0-9_]{0,78}\.py)'(?: -Encoding utf8)? -Value '[^'\r\n]*'\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50));

    internal static TestRecheck? Failed(string command, string identity, int? exit, string output)
    {
        if (exit != 1 || !output.Contains("AssertionError", StringComparison.Ordinal) ||
            !output.TrimEnd().EndsWith("FAILED (failures=1)", StringComparison.Ordinal) ||
            output.Contains("Permission", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("denied", StringComparison.OrdinalIgnoreCase)) return null;
        var match = PythonTest.Match(command);
        return match.Success ? new(identity, match.Groups["name"].Value + ".py") : null;
    }

    private string? Digest(string project, string cwd)
    {
        try
        {
            if (!string.Equals(Path.GetFullPath(project), Path.GetFullPath(cwd), StringComparison.OrdinalIgnoreCase)) return null;
            using var stream = File.OpenRead(Safety.Resolve(project, FileName));
            return stream.Length <= 1_048_576 ? Convert.ToHexString(SHA256.HashData(stream)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    internal string? BeforeWrite(string project, string cwd, string command)
    {
        var match = LiteralWrite.Match(command);
        return match.Success && match.Groups["name"].Value == FileName ? Digest(project, cwd) : null;
    }

    internal TestRecheck? AfterWrite(string project, string cwd, string? before, bool succeeded)
    {
        if (!succeeded || before == null) return null;
        var after = Digest(project,cwd);
        return after == null || after == before ? null : this with { NewDigest=after };
    }

    internal bool CanRetest(string project, string cwd, string identity) =>
        NewDigest != null && identity == Identity && NewDigest == Digest(project,cwd);
}
