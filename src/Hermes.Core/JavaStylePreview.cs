using System.Text.RegularExpressions;

namespace Hermes.Core;

internal static class JavaStylePreview
{
    private static readonly Regex Hunk = new(@"^@@ -[0-9]+(?:,[0-9]+)? \+([0-9]+)(?:,[0-9]+)? @@",RegexOptions.CultureInvariant);

    internal static string Report(string root,string relative,string diff,bool isNew,int? exactChangedLine = null,string declaredEncoding = "")
    {
        if(!relative.EndsWith(".java",StringComparison.OrdinalIgnoreCase)) return "";
        try {
            var path = Safety.Resolve(root,relative);
            if(!File.Exists(path)) return "";
            var rootConfig = Safety.Resolve(root,".editorconfig");
            if(!File.Exists(rootConfig)) return "";
            // Do not guess precedence/dialect for nested files, parent repositories or complex glob overrides.
            for (var parent=Path.GetDirectoryName(path); parent != null && !parent.Equals(root,StringComparison.OrdinalIgnoreCase); parent=Path.GetDirectoryName(parent)) {
                var nested=Safety.Resolve(root,Path.GetRelativePath(root,Path.Combine(parent,".editorconfig")));
                if(File.Exists(nested)) return "\n[Java: 중첩 EditorConfig 설정은 직접 검토하세요. 파일은 바꾸지 않았습니다.]";
            }
            var style=ProjectSourceText.Read(root,".editorconfig").Text;
            if(!TryStyle(style,Path.GetFileName(relative),out var spaces,out var trim)) return "";
            if(!spaces&&!trim)return "";
            var source=ProjectSourceText.Read(root,relative,declaredEncoding).Text;
            if(source.Contains("\"\"\"") || source.Contains("/*") || source.Contains("\\u"))
                return "\n[Java: 텍스트 블록·블록 주석·유니코드 이스케이프가 있어 포맷 검사는 생략했습니다. 파일은 바꾸지 않았습니다.]";
            var issues=Find(source,diff,isNew,spaces,trim,exactChangedLine);
            if(issues.Count==0)return "";
            return "\n[Java 변경행 스타일 확인 · 읽기 전용]\n" + string.Join("\n",issues.Select(i=>"  "+i))+"\n";
        } catch(Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return "\n[Java 변경행 포맷 확인을 건너뜀: " + Safety.Redact(ex.Message) + "]";
        }
    }

    private static bool TryStyle(string text,string name,out bool spaces,out bool trim)
    {
        spaces=false;trim=false;bool match=false, seenRoot=false, inSection=false;
        foreach(var value in text.Replace("\r\n","\n").Split('\n')) {
            var line=value.Trim();
            if(line.Length==0||line[0] is '#' or ';')continue;
            if(line.StartsWith('[')&&line.EndsWith(']')) {
                inSection=true;var pattern=line[1..^1].Trim();
                if(pattern is "*" or "*.java" or "**.java" or "**/*.java")match=true;
                else if(!pattern.Any(c=>c is '*' or '?' or '{' or '}' or '[' or ']' or '/'))match=pattern.Equals(name,StringComparison.Ordinal);
                // Recognize clearly unrelated extension patterns; any nontrivial glob falls back to review only.
                else if(Regex.IsMatch(pattern,@"^\*\.[a-zA-Z0-9]+$"))match=false;
                else return false;
                continue;
            }
            var fields=line.Split('=',2,StringSplitOptions.TrimEntries);
            if(fields.Length!=2)return false;
            if(!inSection && fields[0].Equals("root",StringComparison.OrdinalIgnoreCase)) seenRoot=fields[1].Equals("true",StringComparison.OrdinalIgnoreCase);
            if(!match)continue;
            var key=fields[0].ToLowerInvariant();var valueLower=fields[1].ToLowerInvariant();
            if(key=="trim_trailing_whitespace")trim=valueLower=="true";
            if(key=="indent_style")spaces=valueLower=="space";
        }
        return seenRoot;
    }

    internal static IReadOnlyList<string> Find(string source,string diff,bool isNew,bool spaces,bool trim,int? exactChangedLine = null)
    {
        var lines=source.Replace("\r\n","\n").Replace('\r','\n').Split('\n');
        var changed=new HashSet<int>();
        if(exactChangedLine is { } changedLine) changed.Add(changedLine);
        else if(!isNew) {
            int current=0; bool inside=false;
            foreach(var row in diff.Split('\n')) {
                var match=Hunk.Match(row);
                if(match.Success){inside=int.TryParse(match.Groups[1].Value,out current);continue;}
                if(!inside||row.Length==0)continue;
                if(row[0]=='+') {
                    // Reject mismatched/stale hunks rather than reporting against the wrong version.
                    if(current<1||current>lines.Length||row[1..].TrimEnd('\r')!=lines[current-1])return [];
                    changed.Add(current++);
                } else if(row[0]==' ') current++;
                else if(row[0] is not '-' and not '\\') inside=false;
            }
        }
        var result=new List<string>();
        for(int i=0;i<lines.Length&&result.Count<25;i++) {
            if(!isNew&&!changed.Contains(i+1))continue;
            var line=lines[i];
            var leading=line.TakeWhile(c=>c is ' ' or '\t');
            if(spaces&&leading.Contains('\t'))result.Add($"L{i+1}: space 들여쓰기 설정에 탭이 있습니다.");
            if(trim&&line.Length>0&&line[^1] is ' ' or '\t')result.Add($"L{i+1}: 줄 끝 공백이 있습니다.");
        }
        return result;
    }
}
