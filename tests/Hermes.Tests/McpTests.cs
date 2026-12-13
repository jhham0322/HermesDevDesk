using System.Collections.Concurrent;
using System.Text.Json;
using Hermes.Core;
internal static class McpTests
{
    internal static async Task Run(string root, string cli, string reportPath)
    {
        Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "hello.txt"), "HERMES_MCP_READ_OK"); File.WriteAllText(Path.Combine(root, ".env"), "TEST_ONLY_EXCLUDED");
        var queue = new ConcurrentQueue<Action>(); var records = new List<string>();
        await using var session = new ProjectMcpSession(root, Path.Combine(Path.GetDirectoryName(root)!, "mcp-engine-home"), Environment.ProcessPath!, true, a => queue.Enqueue(a));
        session.Log += s => Console.WriteLine("MCP: " + s);
        void Pump() { while (queue.TryDequeue(out var a)) a(); }
        await session.ConnectAsync(cli); Pump();
        void Check(bool condition, string text) { if (!condition) throw new Exception(text); records.Add("PASS " + text); Console.WriteLine(records[^1]); }
        Check(session.Tools.Count == 6 && session.Status.Contains("connected"), "official MCP discovery uses credential-free local server");
        var read = await session.CallAsync("read_project_text", JsonSerializer.SerializeToElement(new { relativePath = "hello.txt" })); Pump(); Check(read.GetRawText().Contains("HERMES_MCP_READ_OK"), "official MCP direct tool call reads selected project");
        var list = await session.CallAsync("list_project_files", JsonSerializer.SerializeToElement(new { })); Pump(); Check(!list.GetRawText().Contains(".env"), "MCP listing excludes secret paths");
        var escape = await session.CallAsync("read_project_text", JsonSerializer.SerializeToElement(new { relativePath = "../outside.txt" })); Pump(); Check(escape.Property("isError") is { ValueKind: JsonValueKind.True }, "MCP outside path returns tool error");
        var error = await session.CallAsync("error_demo", JsonSerializer.SerializeToElement(new { })); Pump(); Check(error.GetRawText().Contains("HERMES_MCP_EXPECTED_ERROR") && error.Property("isError") is { ValueKind: JsonValueKind.True }, "MCP error is distinguished from success");
        async Task<JsonElement> ConfirmCall(bool accept, string path)
        {
            var call = session.CallAsync("write_project_note", JsonSerializer.SerializeToElement(new { relativePath = path, text = "HERMES_MCP_WRITE_OK" }));
            var until = DateTime.UtcNow.AddSeconds(15);
            while (session.Approvals.Count == 0 && !call.IsCompleted && DateTime.UtcNow < until) { Pump(); await Task.Delay(25); }
            Pump(); if (session.Approvals.Count != 1) throw new Exception("MCP elicitation absent");
            Check(!File.Exists(Path.Combine(root, path)), "MCP file not created before explicit approval");
            await session.AnswerAsync(session.Approvals.Single(), accept); var result = await call; Pump(); return result;
        }
        var declined = await ConfirmCall(false, "declined.txt"); Check(!File.Exists(Path.Combine(root, "declined.txt")) && declined.GetRawText().Contains("DECLINED"), "MCP decline preserves filesystem");
        await ConfirmCall(true, "approved.txt"); Check(File.ReadAllText(Path.Combine(root, "approved.txt")) == "HERMES_MCP_WRITE_OK", "MCP accepted one-off confirmation creates only new scoped file");
        var conflict = await session.CallAsync("write_project_note", JsonSerializer.SerializeToElement(new { relativePath = "approved.txt", text = "NO_OVERWRITE" })); Pump(); Check(conflict.Property("isError") is { ValueKind: JsonValueKind.True } && File.ReadAllText(Path.Combine(root, "approved.txt")) == "HERMES_MCP_WRITE_OK", "MCP existing data conflict rejected");
        File.WriteAllText(Path.Combine(root,".editorconfig"),"root = true\n[*.java]\ntrim_trailing_whitespace = true\n");
        var java = Path.Combine(root, "Scoped.java");
        var cp949 = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(949)!;
        var oldBytes = cp949.GetBytes("class Demo {\r\n    // 지켜야 할 주석 \r\n    String s = \"기존\";\r\n}\r\n");
        var newBytes = cp949.GetBytes("class Demo {\r\n    // 지켜야 할 주석 \r\n    String s = \"신규\"; \r\n}\r\n");
        File.WriteAllBytes(java, oldBytes);
        async Task<JsonElement> ConfirmEdit(bool accept, bool stale = false)
        {
            var call = session.CallAsync("replace_project_text", JsonSerializer.SerializeToElement(new { relativePath = "Scoped.java", oldText = "기존\";", newText = "신규\"; ", encoding = "cp949" }));
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (session.Approvals.Count == 0 && !call.IsCompleted && DateTime.UtcNow < deadline) { Pump(); await Task.Delay(25); }
            Pump();
            Check(session.Approvals.Count == 1 && File.ReadAllBytes(java).SequenceEqual(oldBytes), "Actual MCP exact Java edit always asks before touching source bytes");
            if(stale) File.WriteAllBytes(java, [..oldBytes, 0x20]);
            await session.AnswerAsync(session.Approvals.Single(), accept);
            var result = await call; Pump(); return result;
        }
        var denied=await ConfirmEdit(false);
        Check(denied.GetRawText().Contains("DECLINED") && File.ReadAllBytes(java).SequenceEqual(oldBytes), "Actual MCP decline leaves CP949 Java source byte-identical");
        var staleResult=await ConfirmEdit(true,true);
        Check(staleResult.Property("isError")?.ValueKind == JsonValueKind.True && File.ReadAllBytes(java).SequenceEqual([..oldBytes,(byte)0x20]), "Actual MCP stale preview does not overwrite an intervening edit");
        File.WriteAllBytes(java,oldBytes);
        var accepted=await ConfirmEdit(true);
        Check(accepted.Property("isError")?.ValueKind != JsonValueKind.True && File.ReadAllBytes(java).SequenceEqual(newBytes), "Actual MCP accepted edit preserves CP949/CRLF and untouched Korean source bytes");
        var report=accepted.GetProperty("content")[0].GetProperty("text").GetString()!;
        Check(report.Contains("L3:") && !report.Contains("L2:"), "Approved Java edit automatically checks only the changed line and does not format untouched code");
        await session.RefreshAsync(); Pump(); Check(session.Tools.Count == 6, "MCP inventory refresh after errors");
        File.WriteAllText(reportPath, JsonSerializer.Serialize(new { checks = records, modelCalls = 0, credentials = "none", source = "official public CLI + built-in local MCP", root }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
