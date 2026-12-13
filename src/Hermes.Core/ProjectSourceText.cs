using System.Text;
using System.Text.RegularExpressions;

namespace Hermes.Core;

// Narrow literal edits only. The local MCP prompts for each edit before applying it.
internal static class ProjectSourceText
{
    internal sealed record Snapshot(byte[] Bytes, string Text, Encoding Encoding, int BomBytes);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Regex Terminator = new(@"\r\n|\n|\r", RegexOptions.CultureInvariant);
    private const int MaxBytes = 1_000_000;

    internal static Snapshot Read(string root, string relative, string declared = "")
    {
        var path = Safety.Resolve(root, relative);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxBytes) throw new HermesException("Text preview is limited to 1 MB.");
        var raw = new byte[checked((int)stream.Length)]; stream.ReadExactly(raw);
        return Decode(raw, declared);
    }

    internal static Snapshot Decode(byte[] raw, string declared = "")
    {
        var bom = raw.AsSpan().StartsWith(new byte[] { 239, 187, 191 }) ? 3 : 0;
        if (raw.Contains((byte)0) || raw.AsSpan().StartsWith(new byte[] { 255, 254 }) ||
            raw.AsSpan().StartsWith(new byte[] { 254, 255 }))
            throw new HermesException("Unsupported binary/Unicode encoding. No automatic conversion or edit was made.");
        var coding = declared.Trim().ToLowerInvariant();
        Encoding encoding = coding switch {
            "" or "utf-8" or "utf8" => StrictUtf8,
            "cp949" or "windows-949" when bom == 0 => Legacy949(),
            _ => throw new HermesException("Unsupported or conflicting declared encoding. Choose UTF-8 or explicitly confirmed CP949.")
        };
        try {
            var text = encoding.GetString(raw, bom, raw.Length - bom);
            if (text.Contains('\uFFFD') || !raw.AsSpan(bom).SequenceEqual(encoding.GetBytes(text)))
                throw new HermesException("Text encoding is ambiguous or contains a replacement character; no automatic conversion or edit was made.");
            return new(raw, text, encoding, bom);
        } catch (DecoderFallbackException) {
            throw new HermesException("Text is not valid in the selected encoding. Explicitly select CP949 only if known; no automatic conversion or edit was made.");
        }
    }

    private static Encoding Legacy949() => CodePagesEncodingProvider.Instance.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
        ?? throw new HermesException("CP949 is unavailable; no automatic conversion or edit was made.");

    internal static byte[] ReplaceLiteral(Snapshot snapshot, string oldText, string newText)
        => ReplaceLiteral(snapshot,oldText,newText,out _);

    internal static byte[] ReplaceLiteral(Snapshot snapshot, string oldText, string newText, out int? exactChangedLine)
    {
        exactChangedLine=null;
        if (oldText.Length is < 1 or > 4000 || newText.Length is < 1 or > 4000 || oldText == newText ||
            oldText.Contains('\0') || newText.Contains('\0') || newText.Contains('\uFFFD'))
            throw new HermesException("A nonempty exact before/after text span of at most 4,000 characters is required.");
        var styles = Terminator.Matches(snapshot.Text).Select(m => m.Value).Distinct().Take(2).ToArray();
        if (styles.Length == 1) {
            oldText = Terminator.Replace(oldText, styles[0]);
            newText = Terminator.Replace(newText, styles[0]);
        } else if (Terminator.IsMatch(oldText) || Terminator.IsMatch(newText)) {
            throw new HermesException("Mixed or undetermined line ending: only single-line literal edits are supported. No file changed.");
        }
        var index = snapshot.Text.IndexOf(oldText, StringComparison.Ordinal);
        if (index < 0 || snapshot.Text.IndexOf(oldText, index + 1, StringComparison.Ordinal) >= 0)
            throw new HermesException("Exact source span was missing or not unique. No file changed.");
        if (!Terminator.IsMatch(oldText) && !Terminator.IsMatch(newText))
            exactChangedLine=Terminator.Count(snapshot.Text.AsSpan(0,index))+1;
        try {
            var start = snapshot.BomBytes + snapshot.Encoding.GetByteCount(snapshot.Text.AsSpan(0,index));
            var end = start + snapshot.Encoding.GetByteCount(oldText);
            var replacement = snapshot.Encoding.GetBytes(newText);
            if (snapshot.Bytes.Length - (end-start) + replacement.Length > MaxBytes) throw new HermesException("Edited source exceeds 1 MB.");
            return [..snapshot.Bytes[..start], ..replacement, ..snapshot.Bytes[end..]];
        } catch (EncoderFallbackException) {
            throw new HermesException("A character cannot be represented in the file's encoding. No file changed.");
        }
    }

    internal static void Save(string root, string relative, byte[]? expected, byte[] replacement)
    {
        var path = Safety.Resolve(root, relative);
        var directory = Path.GetDirectoryName(path) ?? throw new HermesException("An existing project directory is required.");
        if (!Directory.Exists(directory) || Directory.Exists(path)) throw new HermesException("An existing project directory is required.");
        var temporary = Path.Combine(directory,".hermes-text-" + Guid.NewGuid().ToString("N") + ".tmp");
        try {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                file.Write(replacement); file.Flush(true);
            }
            path = Safety.Resolve(root, relative);
            if (expected == null) { File.Move(temporary, path, overwrite:false); return; }
            // Keep existing path and metadata until checks and the atomic replacement succeed.
            // ShareDelete permits File.Replace; no shell/file filter is run in this operation.
            using var old = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (old.Length != expected.Length) throw new HermesException("File changed after preview. No file changed by this edit.");
            var latest = new byte[expected.Length]; old.ReadExactly(latest);
            if (!latest.AsSpan().SequenceEqual(expected)) throw new HermesException("File changed after preview. No file changed by this edit.");
            File.Replace(temporary,path,null);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static byte[] EncodeNew(string text)
    {
        if(text.Contains('\0') || text.Contains('\uFFFD')) throw new HermesException("Invalid or already lossy new text. No file created.");
        return StrictUtf8.GetBytes(text);
    }
}
