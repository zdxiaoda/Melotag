namespace Melotag.Core.Tests;

using System.Text;
using Melotag.Core.Models;
using Melotag.Core.Text;

public class MojibakeRepairTests
{
    private const int Gb18030 = 54936;
    private const int ShiftJis = 932;

    static MojibakeRepairTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Fact]
    public void Candidates_GbkBytesReadAsLatin1_IncludeChineseReading()
    {
        var candidates = MojibakeRepair.Candidates(Misread("周杰伦", Gb18030));

        Assert.Contains(candidates, c => c.Actual == "GB18030" && c.Repaired == "周杰伦");
    }

    [Fact]
    public void Candidates_Utf8BytesReadAsLatin1_IncludeChineseReading()
    {
        var candidates = MojibakeRepair.Candidates(Misread("晴天", Encoding.UTF8.CodePage));

        Assert.Contains(candidates, c => c.Actual == "UTF-8" && c.Repaired == "晴天");
    }

    [Fact]
    public void Candidates_ShiftJisBytesReadAsLatin1_IncludeJapaneseReading()
    {
        var candidates = MojibakeRepair.Candidates(Misread("君の名は", ShiftJis));

        Assert.Contains(candidates, c => c.Actual == "Shift-JIS" && c.Repaired == "君の名は");
    }

    [Fact]
    public void Candidates_MojibakeWithAsciiPrefix_IncludeRepairedReading()
    {
        var candidates = MojibakeRepair.Candidates("01 - " + Misread("晴天", Encoding.UTF8.CodePage));

        Assert.Contains(candidates, c => c.Repaired == "01 - 晴天");
    }

    [Fact]
    public void Candidates_NormalChineseText_IsEmpty()
    {
        // 中文无法用 Latin-1/1252 编码，重读不成立。
        Assert.Empty(MojibakeRepair.Candidates("周杰伦 - 晴天"));
    }

    [Fact]
    public void Candidates_AsciiOnly_IsEmpty()
    {
        // 纯 ASCII 在任何编码下重读结果都与原值相同。
        Assert.Empty(MojibakeRepair.Candidates("Get Lucky"));
    }

    [Fact]
    public void Candidates_TextWithUnencodableCharacter_IsEmpty()
    {
        Assert.Empty(MojibakeRepair.Candidates("锟斤\uFFFD"));
    }

    [Fact]
    public void Candidates_WhenSeveralEncodingsDecode_AllAreListed()
    {
        var candidates = MojibakeRepair.Candidates(Misread("周杰伦", Gb18030));

        Assert.Contains(candidates, c => c.Actual == "GB18030" && c.Repaired == "周杰伦");
        Assert.True(candidates.Count > 1);
    }

    [Fact]
    public void Candidates_Blank_IsEmpty()
    {
        Assert.Empty(MojibakeRepair.Candidates(null));
        Assert.Empty(MojibakeRepair.Candidates(""));
    }

    [Fact]
    public void Scan_ReportsOnlyFieldsWithCandidates()
    {
        var tags = new TrackTags
        {
            Title = Misread("晴天", Gb18030),
            Artist = "周杰伦",
            Album = "叶惠美",
        };

        var repair = Assert.Single(MojibakeRepair.Scan(tags));

        Assert.Equal(FieldKey.Title, repair.Field);
        Assert.Contains(repair.Candidates, c => c.Repaired == "晴天");
    }

    [Fact]
    public void Scan_IgnoresNumericAndUnreadFields()
    {
        var tags = new TrackTags { Year = 2020, Track = 1, Lyricist = "方文山" };

        Assert.Empty(MojibakeRepair.Scan(tags));
    }

    /// <summary>模拟「真实编码写入、被 Latin-1 读出」：ID3v2.3 的 encoding=0 就是这种读法。</summary>
    private static string Misread(string text, int actualCodePage) =>
        Encoding.Latin1.GetString(Encoding.GetEncoding(actualCodePage).GetBytes(text));
}
