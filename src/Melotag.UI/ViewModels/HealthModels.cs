namespace Melotag.UI.ViewModels;

using CommunityToolkit.Mvvm.ComponentModel;
using Melotag.Core.Health;
using Melotag.Core.Models;
using Melotag.Core.Text;
using Melotag.UI.Localization;

/// <summary>体检结果的一行：把核心扫描结果和界面行绑在一起，便于直接执行修复。</summary>
public sealed record HealthRowResult(TrackRowViewModel Row, IReadOnlyList<HealthIssue> Issues);

/// <summary>乱码修复对话框里的一条待选项：一个字段的全部重读候选，由用户选择采用哪一个。</summary>
public sealed partial class MojibakeItemViewModel : ObservableObject
{
    private readonly IReadOnlyList<MojibakeRepair.Candidate> _candidates;

    public MojibakeItemViewModel(TrackRowViewModel row, MojibakeRepair.FieldRepair repair)
    {
        Row = row;
        Field = repair.Field;
        Original = repair.Original;
        _candidates = repair.Candidates;

        var options = new List<string>(repair.Candidates.Count + 1) { Localizer.T("Mojibake.Keep") };
        options.AddRange(repair.Candidates.Select(c => c.Actual + " → " + c.Repaired));
        Options = options;
        Encodings = repair.Candidates.Select(c => c.Actual).ToList();
    }

    public TrackRowViewModel Row { get; }
    public FieldKey Field { get; }
    public string FileName => Row.FileName;
    public string FieldLabel => Localizer.T($"Field.{Field}");
    public string Original { get; }

    /// <summary>下拉选项：第一项是「不修改」，其后依次是各编码的重读结果。</summary>
    public IReadOnlyList<string> Options { get; }

    /// <summary>该字段有哪些编码的重读候选。</summary>
    public IReadOnlyList<string> Encodings { get; }

    [ObservableProperty] private int selectedIndex;

    /// <summary>选中的重读结果；保持「不修改」时为 null。</summary>
    public string? SelectedValue =>
        SelectedIndex <= 0 || SelectedIndex > _candidates.Count ? null : _candidates[SelectedIndex - 1].Repaired;

    /// <summary>统一按某个编码选择；该字段没有这个编码的候选时保持不变并返回 false。</summary>
    public bool SelectEncoding(string encoding)
    {
        for (var i = 0; i < _candidates.Count; i++)
        {
            if (!string.Equals(_candidates[i].Actual, encoding, StringComparison.Ordinal)) continue;

            SelectedIndex = i + 1;
            return true;
        }

        return false;
    }
}
