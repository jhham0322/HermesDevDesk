namespace Hermes.Core;

internal static class WindowsCommandText
{
    // Scope only to this child PowerShell. Never set chcp or any host/global file encoding.
    internal const string Utf8Preamble = "$OutputEncoding = [System.Text.UTF8Encoding]::new($false); [Console]::OutputEncoding = $OutputEncoding;\n";
    internal static string Shell(string script) => Utf8Preamble + script;
    internal static string MarkLoss(string text) => text.Contains('\uFFFD')
        ? "[출력에 복원할 수 없는 대체 문자가 있습니다. 원본 파일이 손상됐다는 뜻은 아닙니다.]\n" + text : text;
}
