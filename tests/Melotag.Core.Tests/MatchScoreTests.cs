namespace Melotag.Core.Tests;

using System.Text;
using Melotag.Core.Sources;

public class MatchScoreTests
{
    [Fact]
    public void Evaluate_AllFieldsEqual_ScoresOne()
    {
        var query = new TagQuery { Title = "晴天", Artist = "周杰伦", Album = "叶惠美" };
        var candidate = new TagCandidate("src", "晴天", Artist: "周杰伦", Album: "叶惠美");

        Assert.Equal(1, MatchScore.Evaluate(query, candidate), 6);
    }

    [Fact]
    public void Evaluate_IgnoresCaseAndSurroundingWhitespace()
    {
        var query = new TagQuery { Title = "  Hello World ", Artist = "ARTIST" };
        var candidate = new TagCandidate("src", "hello world", Artist: "artist");

        Assert.Equal(1, MatchScore.Evaluate(query, candidate), 6);
    }

    [Fact]
    public void Evaluate_FallsBackToFileNameWhenTitleMissing()
    {
        var query = new TagQuery { FileName = "晴天" };
        var candidate = new TagCandidate("src", "晴天");

        Assert.Equal(1, MatchScore.Evaluate(query, candidate), 6);
    }

    [Fact]
    public void Evaluate_FileNameWithArtistAndTitle_IsParsedBeforeComparing()
    {
        var query = new TagQuery { FileName = "ChiliChill - 恋爱困难少男" };
        var candidate = new TagCandidate(
            "netease", "恋爱困难少男", Artist: "ChiliChill乐团", Album: "每到夜里我就很饿");

        var score = MatchScore.Evaluate(query, candidate);

        // 歌名完全一致 + 歌手仅多出「乐团」后缀，应达到自动应用阈值，而不是整段文件名比对后被丢弃。
        Assert.True(score >= 0.85, $"score was {score}");
    }

    [Fact]
    public void Evaluate_FileNameWithTrackNumber_IgnoresNumericArtist()
    {
        var query = new TagQuery { FileName = "01 - 晴天" };
        var candidate = new TagCandidate("src", "晴天");

        Assert.Equal(1, MatchScore.Evaluate(query, candidate), 6);
    }

    [Fact]
    public void Evaluate_OnlyUsesFieldsPresentOnBothSides()
    {
        // 查询没有专辑：专辑权重不参与，标题 + 艺术家完全一致即满分
        var query = new TagQuery { Title = "晴天", Artist = "周杰伦" };
        var candidate = new TagCandidate("src", "晴天", Artist: "周杰伦", Album: "叶惠美");

        Assert.Equal(1, MatchScore.Evaluate(query, candidate), 6);
    }

    [Fact]
    public void Evaluate_NoComparableSignal_ReturnsHalf()
    {
        var query = new TagQuery { Duration = TimeSpan.FromSeconds(200) };
        var candidate = new TagCandidate("src", "晴天");

        Assert.Equal(0.5, MatchScore.Evaluate(query, candidate), 6);
    }

    /// <summary>带后缀的候选（Live / Remaster）必须掉到自动应用阈值 0.85 以下，交给确认队列。</summary>
    [Fact]
    public void Evaluate_SuffixedTitle_StaysBelowAutoApplyThreshold()
    {
        var query = new TagQuery { Title = "晴天", Artist = "周杰伦", Album = "叶惠美" };
        var candidate = new TagCandidate("src", "晴天 (Live)", Artist: "周杰伦", Album: "叶惠美");

        Assert.True(MatchScore.Evaluate(query, candidate) < 0.85);
    }

    [Fact]
    public void Evaluate_WeightsTitleHighest()
    {
        var query = new TagQuery { Title = "晴天", Artist = "周杰伦", Album = "叶惠美" };

        var titleOff = MatchScore.Evaluate(query, new TagCandidate("src", "完全不同的歌", Artist: "周杰伦", Album: "叶惠美"));
        var albumOff = MatchScore.Evaluate(query, new TagCandidate("src", "晴天", Artist: "周杰伦", Album: "其它专辑"));

        Assert.True(titleOff < albumOff);
    }

    [Fact]
    public void Similarity_IsBoundedAndSymmetric()
    {
        Assert.Equal(1, MatchScore.Similarity("晴天", " 晴天 "), 6);
        Assert.Equal(0, MatchScore.Similarity("晴天", ""), 6);
        Assert.Equal(2.0 / 3.0, MatchScore.Similarity("abc", "abd"), 6);
        Assert.Equal(MatchScore.Similarity("abc", "abd"), MatchScore.Similarity("abd", "abc"), 6);
    }

    [Fact]
    public void Similarity_TreatsCanonicallyEquivalentUnicodeAsEqual()
    {
        var nfc = "Café が";
        var nfd = "Cafe\u0301 か\u3099";

        Assert.Equal(nfc.Normalize(NormalizationForm.FormC), nfd.Normalize(NormalizationForm.FormC));
        Assert.Equal(1, MatchScore.Similarity(nfc, nfd), 6);
    }

    [Fact]
    public void EffectiveScore_ClampsOutOfRangeAndDefaultsMissingToZero()
    {
        // 无分数或非有限值按 0 处理，越界值钳制到 0..1，阈值决策不受脏数据影响。
        Assert.Equal(0, new TagCandidate("src", "t").EffectiveScore, 6);
        Assert.Equal(0, new TagCandidate("src", "t", Score: double.NaN).EffectiveScore, 6);
        Assert.Equal(0, new TagCandidate("src", "t", Score: double.PositiveInfinity).EffectiveScore, 6);
        Assert.Equal(1, new TagCandidate("src", "t", Score: 1.7).EffectiveScore, 6);
        Assert.Equal(0, new TagCandidate("src", "t", Score: -0.4).EffectiveScore, 6);
        Assert.Equal(0.85, new TagCandidate("src", "t", Score: 0.85).EffectiveScore, 6);
    }
}
