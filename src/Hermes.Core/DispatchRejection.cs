using System.Text.Json;

namespace Hermes.Core;

// Protocol rejections provide a correction target, not authority to execute.
internal sealed class DispatchRejection(string code, string field, string nextAction, string message) : HermesException(message)
{
    // The engine forwards tool replies as text. Preserve readable Korean for
    // existing consumers while keeping JSON and HTML-sensitive escapes intact.
    private static readonly JsonSerializerOptions WireFormat = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(
            System.Text.Unicode.UnicodeRanges.BasicLatin,
            System.Text.Unicode.UnicodeRanges.HangulSyllables)
    };

    internal string Reply(TaskProcess? process)
    {
        var current = process?.Items.FirstOrDefault(i => i.State == "running");
        var next = process == null || process.NeedsPlan ? null : current ?? WorkQueue.Next(process);
        return JsonSerializer.Serialize(new
        {
            kind = "input_rejected", code, field, nextAction,
            itemId = next?.Id, itemState = next?.State, itemKind = next?.Kind,
            message = ExecutionMemory.Clean(Message, 600)
        }, WireFormat);
    }
}
