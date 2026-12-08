namespace Melotag.Core.Tests;

using Melotag.Core.Edit;
using Melotag.Core.Models;

public class BatchEditTests
{
    [Fact]
    public void Apply_SetValueOnTextField_ReturnsValue()
    {
        var result = BatchEdit.Apply("旧值", new BatchEditOperation(FieldKey.Album, BatchEditKind.SetValue, "新值"));

        Assert.Equal("新值", result);
    }

    [Fact]
    public void Apply_SetValueWithBlank_ClearsField()
    {
        var result = BatchEdit.Apply("旧值", new BatchEditOperation(FieldKey.Comment, BatchEditKind.SetValue, "   "));

        Assert.Null(result);
    }

    [Fact]
    public void Apply_SetValueOnNumericField_NormalizesNumber()
    {
        var result = BatchEdit.Apply(null, new BatchEditOperation(FieldKey.Year, BatchEditKind.SetValue, " 2020 "));

        Assert.Equal("2020", result);
    }

    [Fact]
    public void Apply_SetValueOnNumericFieldWithText_Throws()
    {
        var operation = new BatchEditOperation(FieldKey.Track, BatchEditKind.SetValue, "A1");

        Assert.Throws<ArgumentException>(() => BatchEdit.Apply("1", operation));
    }

    [Fact]
    public void Apply_AddAffix_WrapsExistingValue()
    {
        var operation = new BatchEditOperation(FieldKey.Title, BatchEditKind.AddAffix, "[", "]");

        Assert.Equal("[晴天]", BatchEdit.Apply("晴天", operation));
    }

    [Fact]
    public void Apply_AddAffix_LeavesBlankFieldUntouched()
    {
        var operation = new BatchEditOperation(FieldKey.Title, BatchEditKind.AddAffix, "[", "]");

        Assert.Null(BatchEdit.Apply(null, operation));
    }

    [Fact]
    public void Apply_AddAffixWithoutPrefixOrSuffix_Throws()
    {
        var operation = new BatchEditOperation(FieldKey.Title, BatchEditKind.AddAffix);

        Assert.Throws<ArgumentException>(() => BatchEdit.Apply("晴天", operation));
    }

    [Fact]
    public void Apply_ReplaceText_IgnoresCaseByDefault()
    {
        var operation = new BatchEditOperation(FieldKey.Artist, BatchEditKind.ReplaceText, "jay", "周杰伦");

        Assert.Equal("周杰伦 - 晴天", BatchEdit.Apply("Jay - 晴天", operation));
    }

    [Fact]
    public void Apply_ReplaceTextWithMatchCase_KeepsDifferentCase()
    {
        var operation = new BatchEditOperation(
            FieldKey.Artist, BatchEditKind.ReplaceText, "jay", "周杰伦", MatchCase: true);

        Assert.Equal("Jay - 晴天", BatchEdit.Apply("Jay - 晴天", operation));
    }

    [Fact]
    public void Apply_ReplaceTextOnNumericField_Throws()
    {
        var operation = new BatchEditOperation(FieldKey.Year, BatchEditKind.ReplaceText, "20", "19");

        Assert.Throws<ArgumentException>(() => BatchEdit.Apply("2020", operation));
    }

    [Fact]
    public void Apply_FieldThatIsNeverWritten_Throws()
    {
        var operation = new BatchEditOperation(FieldKey.Lyricist, BatchEditKind.SetValue, "方文山");

        Assert.Throws<ArgumentException>(() => BatchEdit.Apply(null, operation));
    }

    [Fact]
    public void EditableFields_ExcludeLyricistAndLyrics()
    {
        Assert.DoesNotContain(FieldKey.Lyricist, BatchEdit.EditableFields);
        Assert.DoesNotContain(FieldKey.Lyrics, BatchEdit.EditableFields);
    }
}
