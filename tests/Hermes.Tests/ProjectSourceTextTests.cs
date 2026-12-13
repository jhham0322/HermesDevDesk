using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Hermes.Core;

internal static class ProjectSourceTextTests
{
    internal static async Task Run(string root, Action<bool,string> check)
    {
        Directory.CreateDirectory(root);
        var utf8 = new UTF8Encoding(false,true);
        var cp = CodePagesEncodingProvider.Instance.GetEncoding(949)!;
        const string before = "class 예제 {\n    // 한글 주석\n    String s = \"기존 값\";\n}\n";
        const string after = "class 예제 {\n    // 한글 주석\n    String s = \"수정 값\";\n}\n";
        foreach(var config in new[] { (Encoding:(Encoding)utf8,Bom:false,Eol:"\n",Mode:""),(Encoding:(Encoding)utf8,Bom:true,Eol:"\r\n",Mode:"utf-8"),(Encoding:cp,Bom:false,Eol:"\r\n",Mode:"cp949") }) {
            var path=Path.Combine(root,"Example.java");
            byte[] Encode(string value) => [..(config.Bom ? new byte[] {239,187,191} : []), ..config.Encoding.GetBytes(value.Replace("\n",config.Eol))];
            var old=Encode(before);
            File.WriteAllBytes(path,old);
            var snapshot=ProjectSourceText.Read(root,"Example.java",config.Mode);
            var changed=ProjectSourceText.ReplaceLiteral(snapshot,"기존 값","수정 값");
            ProjectSourceText.Save(root,"Example.java",snapshot.Bytes,changed);
            check(File.ReadAllBytes(path).SequenceEqual(Encode(after)), "Atomic literal edit preserves entire expected Korean bytes, BOM and line endings: "+config.Encoding.WebName+"/"+config.Bom);
            bool rejected=false;
            try {ProjectSourceText.Save(root,"Example.java",snapshot.Bytes,changed);} catch(IOException){rejected=true;}
            check(rejected && File.ReadAllBytes(path).SequenceEqual(Encode(after)), "Stale preview cannot overwrite changed file; Korean remains exact");
        }
        bool bad=false;
        try {ProjectSourceText.Decode([0x80,0xff]);} catch(IOException){bad=true;}
        check(bad,"Unspecified legacy/invalid bytes rejected, never silently repaired");
        bool unrepresentable=false;
        try { ProjectSourceText.ReplaceLiteral(ProjectSourceText.Decode(cp.GetBytes("한글"),"cp949"),"한글","🙂"); } catch(IOException) {unrepresentable=true;}
        check(unrepresentable,"Unrepresentable CP949 replacement is refused before a write");
        var mixed=utf8.GetBytes("보존\r\n수정\n마지막\r\n");
        check(ProjectSourceText.ReplaceLiteral(ProjectSourceText.Decode(mixed),"수정","변경").SequenceEqual(utf8.GetBytes("보존\r\n변경\n마지막\r\n")), "Mixed line endings remain byte-exact for a single-line edit");
        var json = JsonSerializer.Serialize(new { text="한글 정상" });
        check(JsonDocument.Parse(json).RootElement.GetProperty("text").GetString()=="한글 정상","JSON Unicode escaping round-trips; escapes are not mojibake");
        var source="\tclass Example {   \n\tvoid changed() {} \n}\n";
        var issues=JavaStylePreview.Find(source,"@@ -2 +2 @@\n- old\n+\tvoid changed() {} \n",false,true,true);
        check(issues.Count==2&&issues.All(i=>i.StartsWith("L2:")),"Style preview covers only current added/modified Java lines, never untouched lines");
        check(JavaStylePreview.Find(source,"@@ -2 +2 @@\n+stale\n",false,true,true).Count==0,"Out-of-date diff produces no speculative style warnings");
        if(OperatingSystem.IsWindows()) {
            byte[] code949=cp.GetBytes("혼합 한글");
            var start = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput=true, RedirectStandardError=true, UseShellExecute=false, CreateNoWindow=true };
            foreach(var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command", WindowsCommandText.Shell("Write-Output '한글 출력'")}) start.ArgumentList.Add(arg);
            using var p=Process.Start(start)!; using var bytes = new MemoryStream();
            await p.StandardOutput.BaseStream.CopyToAsync(bytes); await p.WaitForExitAsync();
            check(p.ExitCode==0&&utf8.GetString(bytes.ToArray()).Trim()=="한글 출력","Native Windows PowerShell redirected bytes are UTF-8 after child-only wrapper");
            // A native tool explicitly emitting CP949 is not valid UTF-8. Once transport replaced bytes, don't fake repair.
            var lost=Encoding.UTF8.GetString(code949);
            check(lost.Contains('\uFFFD') && WindowsCommandText.MarkLoss(lost).EndsWith(lost) &&
                ProjectSourceText.Decode(code949,"cp949").Text=="혼합 한글","Known CP949 bytes decode only by explicit choice; irrecoverable transport text is marked, not rewritten");
        }
    }
}
