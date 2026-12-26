namespace Melotag.Core.Tests;

using Melotag.Core.Merge;
using Melotag.Core.Models;
using Melotag.Core.Sources;
using Melotag.UI.Dialogs;
using Melotag.UI.ViewModels;

public class MatchReviewRowTests
{
    private static TrackRowViewModel CreateRow(string fileName, TrackTags tags) => new(new TrackItem
    {
        Path = Path.Combine("music", fileName),
        DisplayName = fileName,
        Status = TrackStatus.Loaded,
        Tags = tags,
    });

    [Fact]
    public void DefaultFillEmptyOnlyRule_ComputesChangesDuringConstruction()
    {
        // ruleIndex 字段默认值就是 0（FillEmptyOnly），构造时也必须算出差异，不能等用户切规则。
        using var row = CreateRow("a.mp3", new TrackTags { Title = "当前标题" });
        var candidate = new TagCandidate("netease", "新标题", Album: "新专辑");
        var result = new MatchResult(
            row, candidate, 0.9, new OverwriteOptions { Default = OverwriteRule.FillEmptyOnly }, false);

        var view = new MatchReviewRow(result, OverwriteRule.FillEmptyOnly);

        Assert.Contains(view.Changes, change => change.Contains("新专辑"));
        Assert.DoesNotContain(view.Changes, change => change.Contains("新标题"));
    }

    [Fact]
    public void ReplaceRule_ShowsReplacedFields()
    {
        using var row = CreateRow("a.mp3", new TrackTags { Title = "当前标题" });
        var candidate = new TagCandidate("netease", "新标题", Album: "新专辑");
        var result = new MatchResult(
            row, candidate, 0.9, new OverwriteOptions { Default = OverwriteRule.Replace }, false);

        var view = new MatchReviewRow(result, OverwriteRule.Replace);

        Assert.Contains(view.Changes, change => change.Contains("新标题"));
        Assert.Contains(view.Changes, change => change.Contains("新专辑"));
    }

    [Fact]
    public void PerFieldIgnoreFromBatchOptions_IsRespectedInChanges()
    {
        using var row = CreateRow("a.mp3", new TrackTags { Title = "当前标题" });
        var candidate = new TagCandidate("netease", "新标题", Album: "新专辑");
        var overwrite = new OverwriteOptions { Default = OverwriteRule.Replace };
        overwrite.PerField[FieldKey.Album] = OverwriteRule.Ignore;
        var result = new MatchResult(row, candidate, 0.9, overwrite, false);

        var view = new MatchReviewRow(result, OverwriteRule.Replace);

        Assert.Contains(view.Changes, change => change.Contains("新标题"));
        Assert.DoesNotContain(view.Changes, change => change.Contains("新专辑"));
    }
}