namespace Hermes.Core;

internal static class WindowsCommandText
{
    // Scope only to this child PowerShell. Never set chcp or any host/global file encoding.
    internal const string Utf8Preamble = "$OutputEncoding = [System.Text.UTF8Encoding]::new($false); [Console]::OutputEncoding = $OutputEncoding;\n";
    internal static string Shell(string script) => Utf8Preamble + script;
    // The standalone separator prevents a dangling pipeline from swallowing
    // the host's "if" keyword as its next command (which can execute the prefix).
    internal static string WorkShell(string script) => Shell("$ErrorActionPreference='Stop';\n" + script +
        "\n;\nif ($null -ne $LASTEXITCODE) { exit $LASTEXITCODE }");

    internal static string? ParserFailure(string stdout, string stderr, int? exitCode)
    {
        if (exitCode != 1 || !string.IsNullOrWhiteSpace(stdout)) return null;
        var parserCategory = false;
        foreach (var raw in stderr.Split('\n'))
        {
            // Read invariant native fields, not locale-specific text or source lines.
            var line = raw.Trim();
            if (!line.StartsWith("+ ", StringComparison.Ordinal)) continue;
            var separator = line.IndexOf(':');
            if (separator < 0) continue;
            var field = line[2..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (field == "CategoryInfo")
                parserCategory = value.StartsWith("ParserError:", StringComparison.Ordinal);
            else if (field == "FullyQualifiedErrorId" && parserCategory)
            {
                parserCategory = false;
                var hint = value switch
                {
                    "TerminatorExpectedAtEndOfString" => "문자열의 닫는 따옴표 또는 here-string 종료 줄을 확인하세요.",
                    "EmptyPipeElement" => "파이프 뒤에 실행할 명령을 완성하세요.",
                    "MissingFileSpecification" => "리디렉션 뒤에 대상 파일을 지정하세요.",
                    "MissingEndCurlyBrace" or "MissingEndParenthesisInExpression" or "MissingEndParenthesisInMethodCall"
                        => "닫히지 않은 괄호나 블록을 확인하세요.",
                    _ => null
                };
                if (hint != null) return $"PowerShell 구문 오류 ({value}). {hint} 같은 명령을 다시 실행하지 말고 입력을 수정하세요.";
            }
        }
        return null;
    }
    internal static string MarkLoss(string text) => text.Contains('\uFFFD')
        ? "[출력에 복원할 수 없는 대체 문자가 있습니다. 원본 파일이 손상됐다는 뜻은 아닙니다.]\n" + text : text;
}
