using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Hermes.Core;

internal static class PowerShellIntegrityChecks
{
    internal static async Task Run(string root, Action<bool,string> check)
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(root);
        var sample = Path.Combine(root, "공백 한글 파일.json");
        File.WriteAllText(sample, """{"name":"한글","quotes":"He said \"안녕\"."}""", new UTF8Encoding(false));
        async Task<(int Exit, string Out, string Err)> Native(string command, bool work)
        {
            var start = new ProcessStartInfo("powershell.exe")
            {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                work ? WindowsCommandText.WorkShell(command) : WindowsCommandText.Shell(command) }) start.ArgumentList.Add(arg);
            using var p = Process.Start(start)!;
            p.StandardInput.Close();
            var output = p.StandardOutput.ReadToEndAsync(); var error = p.StandardError.ReadToEndAsync();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await p.WaitForExitAsync(deadline.Token); }
            catch (OperationCanceledException) { p.Kill(); throw; }
            return (p.ExitCode, await output, await error);
        }
        foreach (var work in new[]{false,true})
        {
            string source = work ? "work command" : "manual terminal";
            foreach (var (malformed, id) in new[]{
                ("Write-Output \"unterminated", "TerminatorExpectedAtEndOfString"),
                ("Write-Output 'test' |", "EmptyPipeElement"),
                ("Write-Output 'test' >", "MissingFileSpecification"),
                ("@'\nunfinished", "TerminatorExpectedAtEndOfString") })
            {
                var result = await Native("Write-Output 'PREFIX_MUST_NOT_RUN';\n" + malformed, work);
                var syntax = WindowsCommandText.ParserFailure(result.Out, result.Err, result.Exit);
                check(result.Exit != 0 && !result.Out.Contains("PREFIX_MUST_NOT_RUN") &&
                    syntax?.Contains(id, StringComparison.Ordinal) == true, source + ": native parser rejects and never evaluates " + id);
            }
            var quotedPath = sample.Replace("'", "''", StringComparison.Ordinal);
            var valid = await Native($"Get-Content -LiteralPath '{quotedPath}' -Raw -Encoding UTF8 |\nConvertFrom-Json | ConvertTo-Json -Compress", work);
            using var data = JsonDocument.Parse(valid.Out.Trim());
            check(valid.Exit==0 && data.RootElement.GetProperty("name").GetString()=="한글" &&
                 data.RootElement.GetProperty("quotes").GetString()=="He said \"안녕\".", source + ": next command succeeds with byte-safe literal path, Unicode, quotes and pipeline");
            var lone = await Native(">", work);
            check(lone.Exit != 0 && WindowsCommandText.ParserFailure(lone.Out, lone.Err, lone.Exit) is null,
                source + ": isolated > is not mislabeled a PowerShell continuation");
            var cmd = await Native("cmd.exe /d /c echo CMD_BOUNDARY_OK", work);
            check(cmd.Exit == 0 && cmd.Out.Trim() == "CMD_BOUNDARY_OK", source + ": explicit noninteractive cmd child stays supported");
        }
        var nonzero = await Native("cmd.exe /d /c exit 7", true);
        check(nonzero.Exit == 7 && WindowsCommandText.ParserFailure(nonzero.Out, nonzero.Err, nonzero.Exit) is null,
            "ordinary native non-zero exit remains an ordinary error");
    }

    internal static async Task RunEngine(string root, string exe)
    {
        Directory.CreateDirectory(root);
        var projectDir = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        const string malformed = "Write-Output 'PREFIX_MUST_NOT_RUN'; Write-Output abc |";
        const string valid = "Write-Output '후속 한글 확인' | ForEach-Object { $_ }";
        await using (var terminal = new LocalCommandSession(Path.Combine(root,"terminal-home")))
        {
            int writes = 0;
            var bad = await terminal.RunAsync(exe,projectDir,malformed,false,()=>writes++);
            if (!bad.Contains("EmptyPipeElement") || !bad.Contains("구문 오류") || terminal.Running || writes != 1)
                throw new IOException("Official engine terminal syntax/ready regression: " + bad);
            var next = await terminal.RunAsync(exe,projectDir,valid,false,()=>writes++);
            if (!next.StartsWith("exit=0") || !next.Contains("후속 한글 확인") || writes != 2)
                throw new IOException("Official engine terminal re-entry regression: " + next);
        }
        int calls = 0; bool parser = false, withheld = false, corrected = false;
        await using var server = new LoopbackHttp(async (request, stream, ct) =>
        {
            using var doc = JsonDocument.Parse(request.Body); var body = doc.RootElement;
            var n = Interlocked.Increment(ref calls);
            var latestTool = n == 1 ? "" : body.GetProperty("messages").EnumerateArray().LastOrDefault(m => m.Text("role") == "tool").Text("content");
            if (n == 2) parser = latestTool.Contains("EmptyPipeElement") && latestTool.Contains("구문 오류");
            if (n == 3) withheld = latestTool.Contains("powershell_syntax") && latestTool.Contains("correct_input_no_retry");
            if (n == 4) corrected = latestTool.Contains("후속 한글 확인") && latestTool.Contains("exit=0");
            object message;
            if (n <= 3)
            {
                var commandName = body.GetProperty("tools").EnumerateArray()
                    .Select(t => t.GetProperty("function").Text("name")).Single(t => t.EndsWith("hermes_command",StringComparison.Ordinal));
                message = new { role="assistant", tool_calls=new[] { new { id="syntax-call-" + n, type="function",
                    function=new { name=commandName, arguments=JsonSerializer.Serialize(new { purpose="isolated PowerShell syntax fixture", command=n < 3 ? malformed : valid }) } } } };
            }
            else message = new { role="assistant", content="SYNTHETIC_SHELL_FINISHED" };
            var response = JsonSerializer.Serialize(new { id="syntax-" + n, model="syntax-fixture", choices=new[] { new { message, finish_reason=n<=3?"tool_calls":"stop" } } });
            await LoopbackHttp.Reply(stream,200,"application/json",response,ct);
        });
        var actions = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        await using var desk = new DeskController(Path.Combine(root,"work-home"),actions.Enqueue);
        desk.Configure(new() { Endpoint=server.BaseUri.AbsoluteUri+"v1/chat/completions", Deployment="syntax-fixture",
            Protocol=ProviderProtocol.GatewayChatCompletions, UseAdvancedSettings=true }, "SYNTHETIC_SHELL_FIXTURE");
        var project=desk.Register(projectDir); project.BrowserEnabled=project.ComputerEnabled=project.LocalMcpEnabled=false;
        await desk.ConnectAsync(exe, projectDir);
        var task=desk.NewTask(project,"PowerShell regression fixture");
        await desk.StartAsync(task,"Test one local shell tool case.", "syntax-fixture", false);
        var deadline = Stopwatch.StartNew();
        while ((!task.Transcript.Any(x=>x.Text.Contains("SYNTHETIC_SHELL_FINISHED")) || calls<4) && deadline.Elapsed<TimeSpan.FromSeconds(60))
        { while (actions.TryDequeue(out var a)) a(); await Task.Delay(20); }
        while (actions.TryDequeue(out var a)) a();
        var attempts = desk.Memory.Recent(ExecutionMemory.Scope(projectDir)).Where(e => e.Tool == "command" && e.Purpose == "isolated PowerShell syntax fixture").ToArray();
        var recent = attempts.Length;
        if (calls != 4 || !parser || !withheld || !corrected || recent != 2 || attempts.Count(e => e.Succeeded) != 1)
            throw new IOException($"Official engine work guard regression: calls={calls}, parser={parser}, withheld={withheld}, corrected={corrected}, actualEvidence={recent}, status={task.Status}");
        Console.WriteLine("PASS actual engine manual terminal recovery and work-mode native parse/identical retry blocked/corrected command; 2 recorded processes, 0 paid calls");
    }
}
