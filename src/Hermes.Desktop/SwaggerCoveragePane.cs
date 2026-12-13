using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Hermes.Core;

namespace Hermes.Desktop;

internal sealed class SwaggerCoveragePane : DockPanel
{
    private readonly TextBox first=Input(), second=Input(), evidence=Input();
    private readonly TextBlock notice=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,5,0,5)};
    private readonly DataGrid results=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single,
        HeadersVisibility=DataGridHeadersVisibility.Column, EnableRowVirtualization=true};
    private static TextBox Input() => new(){AcceptsReturn=true,IsUndoEnabled=false,Height=78, MaxLength=OfflineApiInspection.MaxInputCharacters,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
    internal SwaggerCoveragePane(Action<TextBox,Action<string>> load)
    {
        Margin=new(7);
        var top=new StackPanel(); SetDock(top,Dock.Top); Children.Add(top);
        top.Children.Add(new TextBlock{Text="파일 두 개를 오프라인에서 비교합니다. 주소 접속·요청 재실행·저장 없이 검사합니다. 값이나 인증 정보는 넣지 마세요.",TextWrapping=TextWrapping.Wrap});
        var input=new TabControl{Margin=new(0,5,0,5)};
        input.Items.Add(EditorTab("전달받은 계약",first,"OpenAPI 3.0/3.1 JSON",load));
        input.Items.Add(EditorTab("Swagger 내보내기",second,"OpenAPI 3.0/3.1 JSON",load));
        input.Items.Add(EditorTab("마스킹한 실행 기록 (선택)",evidence,
            @"[{""method"":""GET"",""route"":""/items/{id}"",""expectedHttp"":200,""observedHttp"":200,""businessCheck"":""not-applicable""}]",load));
        top.Children.Add(input);
        var buttons=new WrapPanel(); top.Children.Add(buttons);
        var run=new Button{Content="Swagger 검사"};run.Click+=(_,_)=>Compare();buttons.Children.Add(run);
        var clear=new Button{Content="입력·결과 지우기"};clear.Click+=(_,_)=>Clear();buttons.Children.Add(clear);
        top.Children.Add(notice);
        Column("메서드",nameof(SwaggerCoverageRow.Method),70);Column("경로",nameof(SwaggerCoverageRow.Route),180);
        Column("상태",nameof(SwaggerCoverageRow.State),150);Column("판정 근거",nameof(SwaggerCoverageRow.Reason),new(1,DataGridLengthUnitType.Star));
        Children.Add(results);
        foreach (var editor in new[] { first, second, evidence })
            editor.TextChanged += (_, _) => { results.ItemsSource = null; notice.Text = ""; };
    }
    private void Column(string label,string field,DataGridLength width)
    {
        var style=new Style(typeof(TextBlock));style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        results.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(field),Width=width,ElementStyle=style});
    }
    private TabItem EditorTab(string title,TextBox editor,string example,Action<TextBox,Action<string>> load)
    {
        var panel=new StackPanel{Margin=new(6)};
        panel.Children.Add(new TextBlock{Text=example,TextWrapping=TextWrapping.Wrap});
        var button=new Button{Content="로컬 JSON 열기…",HorizontalAlignment=HorizontalAlignment.Left};
        button.Click+=(_,_)=>load(editor,s=>notice.Text=s);
        panel.Children.Add(button);panel.Children.Add(editor);
        return new(){Header=title,Content=panel};
    }
    private void Compare()
    {
        var report=OfflineApiInspection.CompareSwagger(first.Text,second.Text,evidence.Text);
        results.ItemsSource=report.Rows;
        notice.Text=$"작업 {report.Rows.Count}개. 정상 확인은 가져온 기록을 근거로만 표시됩니다."+
            (report.Notices.Count==0?"":" "+string.Join(" ",report.Notices));
    }
    internal void Clear()
    { first.Clear(); second.Clear(); evidence.Clear(); notice.Text=""; results.ItemsSource=null; }

    internal void VerifySynthetic()
    {
        const string fixture="""
        {"openapi":"3.1.0","paths":{"/items/{id}":{"parameters":[{"in":"path","name":"id","required":true,"schema":{"type":"integer"}}],"get":{"responses":{"200":{"description":"ok"}}}}}}
        """;
        first.Text=second.Text=fixture;
        Compare();
        if(results.Items.Count!=1 || ((SwaggerCoverageRow)results.Items[0]).State!="미검증")
            throw new InvalidOperationException("Swagger coverage pane failed no-evidence check.");
        evidence.Text="""[{"method":"GET","route":"/items/{id}","expectedHttp":200,"observedHttp":200,"businessCheck":"not-applicable"}]""";
        if(results.Items.Count!=0) throw new InvalidOperationException("Swagger coverage pane retained stale results after input change.");
        Compare();
        if(results.Items.Count!=1||((SwaggerCoverageRow)results.Items[0]).State!="정상 확인")
            throw new InvalidOperationException("Swagger coverage pane failed verified evidence check.");
        Clear();
        if(results.Items.Count!=0||evidence.Text.Length!=0)throw new InvalidOperationException("Swagger coverage pane did not clear local inputs.");
    }
}
